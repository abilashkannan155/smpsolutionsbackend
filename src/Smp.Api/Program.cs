using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.ComponentModel.DataAnnotations;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
var cs = builder.Configuration.GetConnectionString("SmpDatabase") ?? throw new InvalidOperationException("ConnectionStrings:SmpDatabase is required.");
var issuer = builder.Configuration["Jwt:Issuer"] ?? throw new InvalidOperationException("Jwt:Issuer is required.");
var audience = builder.Configuration["Jwt:Audience"] ?? throw new InvalidOperationException("Jwt:Audience is required.");
var signingKey = builder.Configuration["Jwt:SigningKey"] ?? throw new InvalidOperationException("Jwt:SigningKey is required.");
if (Encoding.UTF8.GetByteCount(signingKey) < 32) throw new InvalidOperationException("Jwt:SigningKey must be at least 32 bytes.");

builder.Services.AddDbContext<SmpDbContext>(o => o.UseNpgsql(cs));
builder.Services.AddScoped<PasswordHasher<AdminUser>>();
builder.Services.AddScoped<AuthSessionService>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = issuer, ValidateAudience = true, ValidAudience = audience,
        ValidateIssuerSigningKey = true, IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
        ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30), NameClaimType = "name", RoleClaimType = "role"
    };
    o.Events = new JwtBearerEvents
    {
        OnTokenValidated = async context =>
        {
            var rawId = context.Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub);
            if (!Guid.TryParse(rawId, out var userId)) { context.Fail("Invalid subject."); return; }
            var db = context.HttpContext.RequestServices.GetRequiredService<SmpDbContext>();
            var account = await db.AdminUsers.AsNoTracking().Where(x => x.Id == userId).Select(x => new { x.IsActive, x.Role, x.PasswordChangedAt }).SingleOrDefaultAsync();
            if (account is null || !account.IsActive) { context.Fail("Account is inactive."); return; }
            var tokenPasswordVersion = context.Principal?.FindFirstValue("pwdv");
            var currentPasswordVersion = account.PasswordChangedAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "0";
            if (!string.Equals(tokenPasswordVersion, currentPasswordVersion, StringComparison.Ordinal))
                context.Fail("Password changed; sign in again.");
            else if (!string.Equals(context.Principal?.FindFirstValue("role"), account.Role, StringComparison.Ordinal))
                context.Fail("Role changed; sign in again.");
            else
            {
                var expected = await db.RolePermissions.AsNoTracking().Where(x => x.Role == account.Role).Select(x => x.Permission).OrderBy(x => x).ToArrayAsync();
                var supplied = context.Principal?.FindAll("permission").Select(x => x.Value).OrderBy(x => x).ToArray() ?? [];
                if (!expected.SequenceEqual(supplied)) context.Fail("Role permissions changed; sign in again.");
            }
        }
    };
});
builder.Services.AddAuthorization(o =>
{
    foreach (var permission in Permissions.All) o.AddPolicy(permission, p => p.RequireClaim("permission", permission));
});
builder.Services.AddRateLimiter(o =>
{
    o.AddPolicy("public-enquiry", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 8,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    o.AddPolicy("auth", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    o.RejectionStatusCode = 429;
});
builder.Services.AddCors(o => o.AddPolicy("website", p =>
{
    var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    if (origins.Length > 0) p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
}));
var app = builder.Build();
app.UseHttpsRedirection(); app.UseCors("website"); app.UseRateLimiter(); app.UseAuthentication(); app.UseAuthorization();

app.MapAuthSessionEndpoints(issuer, audience, signingKey, builder.Configuration);

app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));
app.MapGet("/health/ready", async (SmpDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready" }) : Results.Problem("Database unavailable.", statusCode: 503));

app.MapPost("/api/v1/auth/login", async (LoginRequest request, HttpContext context, SmpDbContext db, PasswordHasher<AdminUser> hasher, AuthSessionService sessions) =>
{
    if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["credentials"] = ["Email and password are required."] });
    var email = request.Email.Trim().ToLowerInvariant();
    var user = await db.AdminUsers.SingleOrDefaultAsync(x => x.Email == email);
    if (user is null || !user.IsActive || hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password) == PasswordVerificationResult.Failed)
        return Results.Problem("Invalid email or password.", statusCode: 401);
    user.LastLoginAt = DateTimeOffset.UtcNow; user.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync();
    var session = await sessions.CreateAsync(user, context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());
    AuthRefreshCookie.Set(context, session.RawToken, session.Session.ExpiresAt, context.RequestServices.GetRequiredService<IConfiguration>());
    var expiry = DateTimeOffset.UtcNow.AddMinutes(30);
    var claims = new List<Claim> { new(JwtRegisteredClaimNames.Sub, user.Id.ToString()), new(JwtRegisteredClaimNames.Email, user.Email), new("name", user.FullName), new("role", user.Role), new("pwdv", user.PasswordChangedAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "0") };
    var effectivePermissions = await db.RolePermissions.AsNoTracking().Where(x => x.Role == user.Role).Select(x => x.Permission).ToListAsync();
    claims.AddRange(effectivePermissions.Select(x => new Claim("permission", x)));
    var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
    var token = new JwtSecurityToken(issuer, audience, claims, DateTime.UtcNow, expiry.UtcDateTime, new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
    return Results.Ok(new { accessToken = new JwtSecurityTokenHandler().WriteToken(token), tokenType = "Bearer", expiresAt = expiry,
        user = new { id = user.Id, user.FullName, user.Email, user.Role, permissions = effectivePermissions } });
}).AllowAnonymous().RequireRateLimiting("auth").WithTags("Authentication");

app.MapGet("/api/v1/auth/me", async (ClaimsPrincipal principal, SmpDbContext db) =>
{
    if (!Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id)) return Results.Unauthorized();
    var user = await db.AdminUsers.AsNoTracking().Where(x => x.Id == id && x.IsActive)
        .Select(x => new { id = x.Id, fullName = x.FullName, email = x.Email, role = x.Role, x.CreatedAt, x.LastLoginAt }).SingleOrDefaultAsync();
    if (user is null) return Results.Unauthorized();
    var permissions = await db.RolePermissions.AsNoTracking().Where(x => x.Role == user.role).Select(x => x.Permission).OrderBy(x => x).ToArrayAsync();
    return Results.Ok(new { id = user.id, fullName = user.fullName, email = user.email, role = user.role, createdAt = user.CreatedAt, lastLoginAt = user.LastLoginAt, permissions });
}).RequireAuthorization().WithTags("Authentication");

app.MapPost("/api/v1/auth/change-password", async (ChangePasswordRequest request, ClaimsPrincipal principal, SmpDbContext db, PasswordHasher<AdminUser> hasher, CancellationToken ct) =>
{
    if (!Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId))
        return Results.Unauthorized();
    if (string.IsNullOrWhiteSpace(request.CurrentPassword) || string.IsNullOrWhiteSpace(request.NewPassword) ||
        request.NewPassword.Length < 12 || request.NewPassword.Length > 256 ||
        !request.NewPassword.Any(char.IsUpper) || !request.NewPassword.Any(char.IsLower) ||
        !request.NewPassword.Any(char.IsDigit))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = ["Use 12–256 characters with at least one uppercase letter, one lowercase letter and one number."] });

    var user = await db.AdminUsers.SingleOrDefaultAsync(x => x.Id == userId && x.IsActive, ct);
    if (user is null) return Results.Unauthorized();
    if (hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["currentPassword"] = ["The current password is incorrect."] });
    if (hasher.VerifyHashedPassword(user, user.PasswordHash, request.NewPassword) != PasswordVerificationResult.Failed)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = ["Choose a password you have not used for this account."] });

    user.PasswordHash = hasher.HashPassword(user, request.NewPassword);
    user.PasswordChangedAt = DateTimeOffset.UtcNow;
    user.UpdatedAt = DateTimeOffset.UtcNow;
    var revokedAt = DateTimeOffset.UtcNow;
    await db.AuthSessions.Where(x => x.UserId == userId && x.RevokedAt == null)
        .ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.RevokedAt, revokedAt)
            .SetProperty(x => x.RevokeReason, "password_changed"), ct);
    db.AuditLogs.Add(new AuditLog
    {
        ActorUserId = userId, Action = "admin_user.password_changed", EntityType = "admin_user",
        EntityId = userId.ToString(), Details = "{}"
    });
    await db.SaveChangesAsync(ct);
    return Results.Ok(new { message = "Password changed. Sign in again on all devices." });
}).RequireAuthorization().WithTags("Authentication");

app.MapGet("/api/v1/catalog/categories", async (SmpDbContext db) =>
    Results.Ok(await db.ServiceCategories.AsNoTracking().Where(x => x.IsPublished).OrderBy(x => x.SortOrder)
        .Select(x => new { x.Slug, name = new { en = x.NameEn, ml = x.NameMl }, summary = new { en = x.SummaryEn, ml = x.SummaryMl },
            services = x.Services.Where(s => s.IsPublished).OrderBy(s => s.SortOrder).Select(s => new { s.Slug, name = new { en = s.NameEn, ml = s.NameMl } }) }).ToListAsync()))
    .AllowAnonymous().WithTags("Public catalogue");

app.MapPost("/api/v1/enquiries", async (SubmitEnquiryRequest request, SmpDbContext db) =>
{
    var errors = new Dictionary<string, string[]>();
    void Error(string field, string message) => errors[field] = [message];
    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 100) Error("name", "Name is required (maximum 100 characters).");
    if (request.Email?.Length > 254 || (!string.IsNullOrWhiteSpace(request.Email) && !new EmailAddressAttribute().IsValid(request.Email.Trim()))) Error("email", "Enter a valid email.");
    var digits = request.Phone?.Count(char.IsDigit) ?? 0;
    if (string.IsNullOrWhiteSpace(request.Phone) || request.Phone.Length > 32 || !System.Text.RegularExpressions.Regex.IsMatch(request.Phone, @"^\+?[0-9 ()-]+$") || digits is < 7 or > 15) Error("phone", "Enter a valid phone number.");
    if (string.IsNullOrWhiteSpace(request.Message) || request.Message.Trim().Length > 1000) Error("message", "Message is required (maximum 1,000 characters).");
    if (request.PreferredContactMethod is not ("phone" or "whatsapp" or "email")) Error("preferredContactMethod", "Choose phone, WhatsApp or email.");
    if (!request.Consent) Error("consent", "Consent is required.");
    if (errors.Count > 0) return Results.ValidationProblem(errors);
    var category = await db.ServiceCategories.SingleOrDefaultAsync(x => x.Slug == request.CategorySlug && x.IsPublished);
    if (category is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["categorySlug"] = ["Choose a published category."] });
    ServiceOffering? service = null;
    if (!string.IsNullOrWhiteSpace(request.ServiceSlug))
    {
        service = await db.ServiceOfferings.SingleOrDefaultAsync(x => x.CategoryId == category.Id && x.Slug == request.ServiceSlug && x.IsPublished);
        if (service is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["serviceSlug"] = ["Choose a service in the selected category."] });
    }
    var enquiry = new Enquiry { Name = request.Name.Trim(), Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim().ToLowerInvariant(),
        Phone = request.Phone.Trim(), CategoryId = category.Id, ServiceId = service?.Id, PreferredContactMethod = request.PreferredContactMethod,
        Message = request.Message.Trim(), ConsentAt = DateTimeOffset.UtcNow };
    db.Enquiries.Add(enquiry); await db.SaveChangesAsync();
    return Results.Created($"/api/v1/enquiries/{enquiry.Id}", new { enquiryId = enquiry.Id, enquiry.Status, receivedAt = enquiry.CreatedAt,
        message = "Your enquiry has been received. The SMP team will contact you using your preferred method." });
}).AllowAnonymous().RequireRateLimiting("public-enquiry").WithTags("Enquiries");

var adminEnquiries = app.MapGroup("/api/v1/admin/enquiries").RequireAuthorization(Permissions.ManageEnquiries).WithTags("Enquiry administration");
adminEnquiries.MapGet("/", async (string? status, string? search, int? page, int? pageSize, SmpDbContext db) =>
{
    var q = db.Enquiries.AsNoTracking().AsQueryable();
    if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
    if (!string.IsNullOrWhiteSpace(search)) { var term = search.Trim(); q = q.Where(x => x.Name.Contains(term) || x.Phone.Contains(term) || (x.Email != null && x.Email.Contains(term))); }
    var p = Math.Max(1, page ?? 1); var size = Math.Clamp(pageSize ?? 25, 1, 100); var total = await q.CountAsync();
    var rows = await q.OrderByDescending(x => x.CreatedAt).Skip((p - 1) * size).Take(size)
        .Join(db.ServiceCategories.AsNoTracking(), e => e.CategoryId, c => c.Id, (e,c) => new { e.Id, e.Name, e.Email, e.Phone, categorySlug = c.Slug, categoryName = c.NameEn, e.ServiceId, e.PreferredContactMethod, e.Message, e.Status, e.ConsentAt, e.CreatedAt, e.UpdatedAt, e.InternalNotes }).ToListAsync();
    return Results.Ok(new { items = rows, page = p, pageSize = size, total });
});
adminEnquiries.MapPatch("/{id:guid}", async (Guid id, UpdateEnquiryRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    if (!EnquiryStatuses.All.Contains(request.Status)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["Unknown enquiry status."] });
    if (request.InternalNotes?.Length > 4000) return Results.ValidationProblem(new Dictionary<string, string[]> { ["internalNotes"] = ["Notes are limited to 4,000 characters."] });
    var e = await db.Enquiries.SingleOrDefaultAsync(x => x.Id == id); if (e is null) return Results.NotFound();
    var previous = e.Status; e.Status = request.Status; e.InternalNotes = request.InternalNotes?.Trim(); e.UpdatedAt = DateTimeOffset.UtcNow;
    db.AuditLogs.Add(new AuditLog { ActorUserId = ActorId(principal), Action = "enquiry.updated", EntityType = "enquiry", EntityId = id.ToString(), Details = System.Text.Json.JsonSerializer.Serialize(new { from = previous, to = e.Status }) });
    await db.SaveChangesAsync(); return Results.Ok(new { e.Id, e.Status, e.InternalNotes, e.UpdatedAt });
});

var adminUsers = app.MapGroup("/api/v1/admin/users").RequireAuthorization(Permissions.ManageUsers).WithTags("User administration");
adminUsers.MapGet("/", async (string? search, SmpDbContext db) =>
{
    var q = db.AdminUsers.AsNoTracking().AsQueryable();
    if (!string.IsNullOrWhiteSpace(search)) { var term = search.Trim(); q = q.Where(x => x.FullName.Contains(term) || x.Email.Contains(term)); }
    return Results.Ok(await q.OrderBy(x => x.FullName).Select(x => new { x.Id, x.FullName, x.Email, x.Role, status = x.IsActive ? "active" : "inactive", x.CreatedAt, x.UpdatedAt, x.LastLoginAt }).ToListAsync());
});
adminUsers.MapPost("/", async (CreateAdminUserRequest request, SmpDbContext db, PasswordHasher<AdminUser> hasher, ClaimsPrincipal principal) =>
{
    var name = request.FullName?.Trim() ?? ""; var email = request.Email?.Trim().ToLowerInvariant() ?? "";
    if (name.Length is < 2 or > 120 || !new EmailAddressAttribute().IsValid(email) || string.IsNullOrEmpty(request.Password) || request.Password.Length < 12 || !Permissions.IsKnownRole(request.Role))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["user"] = ["Name, email, role or password does not meet policy; passwords must be at least 12 characters."] });
    if (request.Role == "super_admin" && !principal.HasClaim("permission", Permissions.ManageRoles)) return Results.Forbid();
    if (await db.AdminUsers.AnyAsync(x => x.Email == email)) return Results.Conflict(new { error = "Email already exists." });
    var user = new AdminUser { FullName = name, Email = email, Role = request.Role, PasswordHash = "pending" }; user.PasswordHash = hasher.HashPassword(user, request.Password);
    db.AdminUsers.Add(user); db.AuditLogs.Add(new AuditLog { ActorUserId = ActorId(principal), Action = "admin_user.created", EntityType = "admin_user", EntityId = user.Id.ToString(), Details = System.Text.Json.JsonSerializer.Serialize(new { user.Email, user.Role }) });
    await db.SaveChangesAsync(); return Results.Created($"/api/v1/admin/users/{user.Id}", new { user.Id, user.FullName, user.Email, user.Role });
});
adminUsers.MapPatch("/{id:guid}/status", async (Guid id, SetUserStatusRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    var actor = ActorId(principal); if (actor == id) return Results.Conflict(new { error = "You cannot deactivate your own account." });
    var user = await db.AdminUsers.SingleOrDefaultAsync(x => x.Id == id); if (user is null) return Results.NotFound();
    if (user.Role == "super_admin" && !request.IsActive && await db.AdminUsers.CountAsync(x => x.Role == "super_admin" && x.IsActive) <= 1)
        return Results.Conflict(new { error = "At least one active Super Admin must remain." });
    user.IsActive = request.IsActive; user.UpdatedAt = DateTimeOffset.UtcNow;
    if (!request.IsActive)
    {
        var revokedAt = DateTimeOffset.UtcNow;
        await db.AuthSessions.Where(x => x.UserId == id && x.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.RevokedAt, revokedAt)
                .SetProperty(x => x.RevokeReason, "account_deactivated"));
    }
    db.AuditLogs.Add(new AuditLog { ActorUserId = actor, Action = "admin_user.status_changed", EntityType = "admin_user", EntityId = id.ToString(), Details = System.Text.Json.JsonSerializer.Serialize(new { user.IsActive }) });
    await db.SaveChangesAsync(); return Results.Ok(new { user.Id, status = user.IsActive ? "active" : "inactive" });
});


var adminCategories = app.MapGroup("/api/v1/admin/categories").RequireAuthorization(Permissions.ManageCategories).WithTags("Category administration");
adminCategories.MapGet("/", async (SmpDbContext db) => Results.Ok(await db.ServiceCategories.AsNoTracking().OrderBy(x => x.SortOrder).ThenBy(x => x.NameEn).Select(x => new { x.Id, x.Slug, x.NameEn, x.NameMl, x.SummaryEn, x.SummaryMl, x.IsPublished, x.SortOrder }).ToListAsync()));
adminCategories.MapPost("/", async (SaveCategoryRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    var slug = request.Slug?.Trim().ToLowerInvariant() ?? "";
    if (!System.Text.RegularExpressions.Regex.IsMatch(slug, "^[a-z0-9]+(?:-[a-z0-9]+)*$") || !ValidText(request.NameEn, 160) || !ValidText(request.NameMl, 160) || !ValidText(request.SummaryEn, 1000) || !ValidText(request.SummaryMl, 1000) || request.SortOrder < 0)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["category"] = ["Provide a valid slug, bilingual names and summaries, and non-negative sort order."] });
    if (await db.ServiceCategories.AnyAsync(x => x.Slug == slug)) return Results.Conflict(new { error = "Category slug already exists." });
    var item = new ServiceCategory { Slug = slug, NameEn = request.NameEn.Trim(), NameMl = request.NameMl.Trim(), SummaryEn = request.SummaryEn.Trim(), SummaryMl = request.SummaryMl.Trim(), IsPublished = request.IsPublished, SortOrder = request.SortOrder };
    db.ServiceCategories.Add(item); AddAudit(db, principal, "category.created", "service_category", item.Id.ToString(), new { item.Slug }); await db.SaveChangesAsync();
    return Results.Created($"/api/v1/admin/categories/{item.Id}", new { item.Id, item.Slug });
});
adminCategories.MapPut("/{id:guid}", async (Guid id, SaveCategoryRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    var item = await db.ServiceCategories.SingleOrDefaultAsync(x => x.Id == id); if (item is null) return Results.NotFound();
    var slug = request.Slug?.Trim().ToLowerInvariant() ?? "";
    if (!System.Text.RegularExpressions.Regex.IsMatch(slug, "^[a-z0-9]+(?:-[a-z0-9]+)*$") || !ValidText(request.NameEn, 160) || !ValidText(request.NameMl, 160) || !ValidText(request.SummaryEn, 1000) || !ValidText(request.SummaryMl, 1000) || request.SortOrder < 0)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["category"] = ["Provide valid bilingual category fields and sort order."] });
    if (await db.ServiceCategories.AnyAsync(x => x.Id != id && x.Slug == slug)) return Results.Conflict(new { error = "Category slug already exists." });
    item.Slug = slug; item.NameEn = request.NameEn.Trim(); item.NameMl = request.NameMl.Trim(); item.SummaryEn = request.SummaryEn.Trim(); item.SummaryMl = request.SummaryMl.Trim(); item.IsPublished = request.IsPublished; item.SortOrder = request.SortOrder;
    AddAudit(db, principal, "category.updated", "service_category", id.ToString(), new { item.Slug }); await db.SaveChangesAsync(); return Results.Ok(new { item.Id, item.Slug, item.IsPublished });
});
adminCategories.MapDelete("/{id:guid}", async (Guid id, SmpDbContext db, ClaimsPrincipal principal) =>
{
    var item = await db.ServiceCategories.SingleOrDefaultAsync(x => x.Id == id); if (item is null) return Results.NotFound();
    if (await db.Enquiries.AnyAsync(x => x.CategoryId == id)) return Results.Conflict(new { error = "Category has enquiries; unpublish it instead of deleting it." });
    db.ServiceCategories.Remove(item); AddAudit(db, principal, "category.deleted", "service_category", id.ToString(), new { item.Slug }); await db.SaveChangesAsync(); return Results.NoContent();
});

var adminServices = app.MapGroup("/api/v1/admin/services").RequireAuthorization(Permissions.ManageServices).WithTags("Service administration");
adminServices.MapGet("/", async (Guid? categoryId, SmpDbContext db) =>
{
    var q = db.ServiceOfferings.AsNoTracking().AsQueryable(); if (categoryId.HasValue) q = q.Where(x => x.CategoryId == categoryId.Value);
    return Results.Ok(await q.OrderBy(x => x.Category!.SortOrder).ThenBy(x => x.SortOrder).Select(x => new { x.Id, x.CategoryId, categorySlug = x.Category!.Slug, x.Slug, x.NameEn, x.NameMl, x.IsPublished, x.SortOrder }).ToListAsync());
});
adminServices.MapPost("/", async (SaveServiceRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    var slug = request.Slug?.Trim().ToLowerInvariant() ?? "";
    if (!Guid.TryParse(request.CategoryId, out var categoryId) || !System.Text.RegularExpressions.Regex.IsMatch(slug, "^[a-z0-9]+(?:-[a-z0-9]+)*$") || !ValidText(request.NameEn, 160) || !ValidText(request.NameMl, 160) || request.SortOrder < 0)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["service"] = ["Provide a valid category, slug, bilingual names and sort order."] });
    if (!await db.ServiceCategories.AnyAsync(x => x.Id == categoryId)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["categoryId"] = ["Category does not exist."] });
    if (await db.ServiceOfferings.AnyAsync(x => x.CategoryId == categoryId && x.Slug == slug)) return Results.Conflict(new { error = "Service slug already exists in this category." });
    var item = new ServiceOffering { CategoryId = categoryId, Slug = slug, NameEn = request.NameEn.Trim(), NameMl = request.NameMl.Trim(), IsPublished = request.IsPublished, SortOrder = request.SortOrder };
    db.ServiceOfferings.Add(item); AddAudit(db, principal, "service.created", "service_offering", item.Id.ToString(), new { item.Slug, item.CategoryId }); await db.SaveChangesAsync();
    return Results.Created($"/api/v1/admin/services/{item.Id}", new { item.Id, item.Slug });
});
adminServices.MapPut("/{id:guid}", async (Guid id, SaveServiceRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    var item = await db.ServiceOfferings.SingleOrDefaultAsync(x => x.Id == id); if (item is null) return Results.NotFound();
    var slug = request.Slug?.Trim().ToLowerInvariant() ?? "";
    if (!Guid.TryParse(request.CategoryId, out var categoryId) || !System.Text.RegularExpressions.Regex.IsMatch(slug, "^[a-z0-9]+(?:-[a-z0-9]+)*$") || !ValidText(request.NameEn, 160) || !ValidText(request.NameMl, 160) || request.SortOrder < 0)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["service"] = ["Provide valid service fields and sort order."] });
    if (!await db.ServiceCategories.AnyAsync(x => x.Id == categoryId)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["categoryId"] = ["Category does not exist."] });
    if (await db.ServiceOfferings.AnyAsync(x => x.Id != id && x.CategoryId == categoryId && x.Slug == slug)) return Results.Conflict(new { error = "Service slug already exists in this category." });
    item.CategoryId = categoryId; item.Slug = slug; item.NameEn = request.NameEn.Trim(); item.NameMl = request.NameMl.Trim(); item.IsPublished = request.IsPublished; item.SortOrder = request.SortOrder;
    AddAudit(db, principal, "service.updated", "service_offering", id.ToString(), new { item.Slug, item.CategoryId }); await db.SaveChangesAsync(); return Results.Ok(new { item.Id, item.Slug, item.IsPublished });
});
adminServices.MapDelete("/{id:guid}", async (Guid id, SmpDbContext db, ClaimsPrincipal principal) =>
{
    var item = await db.ServiceOfferings.SingleOrDefaultAsync(x => x.Id == id); if (item is null) return Results.NotFound();
    if (await db.Enquiries.AnyAsync(x => x.ServiceId == id)) return Results.Conflict(new { error = "Service has enquiries; unpublish it instead of deleting it." });
    db.ServiceOfferings.Remove(item); AddAudit(db, principal, "service.deleted", "service_offering", id.ToString(), new { item.Slug }); await db.SaveChangesAsync(); return Results.NoContent();
});

var adminRoles = app.MapGroup("/api/v1/admin/roles").RequireAuthorization(Permissions.ManageRoles).WithTags("Role administration");
adminRoles.MapGet("/", async (SmpDbContext db) =>
{
    var rows = await db.RolePermissions.AsNoTracking().OrderBy(x => x.Role).ThenBy(x => x.Permission).ToListAsync();
    return Results.Ok(Permissions.Roles.Select(role => new { role, permissions = rows.Where(x => x.Role == role).Select(x => x.Permission).ToArray() }));
});
adminRoles.MapPut("/{role}/permissions", async (string role, UpdateRolePermissionsRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    role = role.Trim().ToLowerInvariant();
    if (!Permissions.Roles.Contains(role)) return Results.NotFound();
    if (role == "super_admin") return Results.Conflict(new { error = "Super Admin permissions cannot be reduced." });
    var requested = request.Permissions?.Distinct(StringComparer.Ordinal).ToArray() ?? [];
    if (requested.Any(x => !Permissions.All.Contains(x)) || requested.Length != (request.Permissions?.Length ?? 0))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["permissions"] = ["Choose unique supported permissions."] });
    if (requested.Length == 0)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["permissions"] = ["At least one permission is required for an admin-managed role."] });
    if (requested.Contains(Permissions.ManageRoles) || requested.Contains(Permissions.ManageUsers) || requested.Contains(Permissions.ManageSettings))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["permissions"] = ["Admin-managed roles cannot receive role, user or website-settings administration privileges."] });
    var existing = await db.RolePermissions.Where(x => x.Role == role).ToListAsync();
    db.RolePermissions.RemoveRange(existing);
    db.RolePermissions.AddRange(requested.Select(permission => new RolePermission { Role = role, Permission = permission }));
    AddAudit(db, principal, "role.permissions_updated", "role", role, new { permissions = requested });
    await db.SaveChangesAsync();
    return Results.Ok(new { role, permissions = requested });
});
adminUsers.MapPatch("/{id:guid}/role", async (Guid id, SetUserRoleRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    if (!Permissions.IsKnownRole(request.Role)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["Unknown role."] });
    var user = await db.AdminUsers.SingleOrDefaultAsync(x => x.Id == id); if (user is null) return Results.NotFound();
    if (user.Id == ActorId(principal) && request.Role != "super_admin") return Results.Conflict(new { error = "You cannot downgrade your own account." });
    if (user.Role == "super_admin" && request.Role != "super_admin" && user.IsActive && await db.AdminUsers.CountAsync(x => x.Role == "super_admin" && x.IsActive) <= 1)
        return Results.Conflict(new { error = "At least one active Super Admin must remain." });
    if (request.Role == "super_admin" && !principal.HasClaim("permission", Permissions.ManageRoles)) return Results.Forbid();
    var previous = user.Role; user.Role = request.Role; user.UpdatedAt = DateTimeOffset.UtcNow;
    var revokedAt = DateTimeOffset.UtcNow;
    await db.AuthSessions.Where(x => x.UserId == id && x.RevokedAt == null)
        .ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.RevokedAt, revokedAt)
            .SetProperty(x => x.RevokeReason, "role_changed"));
    AddAudit(db, principal, "admin_user.role_changed", "admin_user", id.ToString(), new { from = previous, to = user.Role, sessionsRevoked = true }); await db.SaveChangesAsync();
    var effectivePermissions = await db.RolePermissions.AsNoTracking().Where(x => x.Role == user.Role).Select(x => x.Permission).OrderBy(x => x).ToArrayAsync();
    return Results.Ok(new { user.Id, user.Role, permissions = effectivePermissions });
}).RequireAuthorization(Permissions.ManageRoles);
app.MapGet("/api/v1/admin/audit-logs", async (string? action, string? entityType, int? page, int? pageSize, SmpDbContext db) =>
{
    var q = db.AuditLogs.AsNoTracking().AsQueryable();
    if (!string.IsNullOrWhiteSpace(action)) q = q.Where(x => x.Action == action);
    if (!string.IsNullOrWhiteSpace(entityType)) q = q.Where(x => x.EntityType == entityType);
    var p = Math.Max(1, page ?? 1); var size = Math.Clamp(pageSize ?? 25, 1, 100); var total = await q.CountAsync();
    var rows = await q.OrderByDescending(x => x.CreatedAt).Skip((p - 1) * size).Take(size).Select(x => new { x.Id, x.ActorUserId, x.Action, x.EntityType, x.EntityId, x.Details, x.CreatedAt }).ToListAsync();
    return Results.Ok(new { items = rows, page = p, pageSize = size, total });
}).RequireAuthorization(Permissions.ViewAuditLogs).WithTags("Audit administration");


var adminContent = app.MapGroup("/api/v1/admin/content/pages").RequireAuthorization(Permissions.ViewContent).WithTags("Content management");
adminContent.MapGet("/", async (SmpDbContext db) => Results.Ok(await db.ContentPages.AsNoTracking().OrderBy(x => x.Slug)
    .Select(x => new { x.Id, x.Slug, x.Title, x.IsPublished, x.UpdatedAt }).ToListAsync()));
adminContent.MapGet("/{slug}", async (string slug, SmpDbContext db) =>
{
    var page = await db.ContentPages.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == slug);
    return page is null ? Results.NotFound() : Results.Ok(new { page.Id, page.Slug, page.Title, contentJson = page.ContentJson, page.IsPublished, page.UpdatedAt });
});
adminContent.MapPut("/{slug}", async (string slug, SaveContentPageRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    if (!System.Text.RegularExpressions.Regex.IsMatch(slug, "^[a-z0-9]+(?:-[a-z0-9]+)*$") ||
        !ValidText(request.Title, 180) || string.IsNullOrWhiteSpace(request.ContentJson) || request.ContentJson.Length > 100000 ||
        !IsJson(request.ContentJson))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["page"] = ["Provide a valid slug, title and JSON content (maximum 100 KB)."] });
    var page = await db.ContentPages.SingleOrDefaultAsync(x => x.Slug == slug);
    if (page is null) { page = new ContentPage { Slug = slug, Title = request.Title.Trim(), ContentJson = request.ContentJson, IsPublished = request.IsPublished }; db.ContentPages.Add(page); }
    else { page.Title = request.Title.Trim(); page.ContentJson = request.ContentJson; page.IsPublished = request.IsPublished; page.UpdatedAt = DateTimeOffset.UtcNow; }
    AddAudit(db, principal, "content_page.saved", "content_page", slug, new { page.IsPublished });
    await db.SaveChangesAsync();
    return Results.Ok(new { page.Id, page.Slug, page.Title, page.IsPublished, page.UpdatedAt });
});
app.MapGet("/api/v1/content/pages/{slug}", async (string slug, SmpDbContext db) =>
{
    var page = await db.ContentPages.AsNoTracking().SingleOrDefaultAsync(x => x.Slug == slug && x.IsPublished);
    return page is null ? Results.NotFound() : Results.Ok(new { page.Slug, page.Title, contentJson = page.ContentJson, page.UpdatedAt });
}).AllowAnonymous().WithTags("Public content");

var adminGallery = app.MapGroup("/api/v1/admin/gallery").RequireAuthorization(Permissions.ManageGallery).WithTags("Gallery management");
adminGallery.MapGet("/", async (SmpDbContext db) =>
{
    var setting = await db.WebsiteSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Key == "gallery.items");
    return Results.Ok(new { itemsJson = setting?.ValueJson ?? "[]", isPublic = setting?.IsPublic ?? false, updatedAt = setting?.UpdatedAt });
});
app.MapGet("/api/v1/gallery", async (SmpDbContext db) =>
{
    var setting = await db.WebsiteSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Key == "gallery.items" && x.IsPublic);
    return Results.Ok(new { itemsJson = setting?.ValueJson ?? "[]" });
}).AllowAnonymous().WithTags("Public gallery");

adminGallery.MapPut("/", async (SaveGalleryRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    if (string.IsNullOrWhiteSpace(request.ItemsJson) || request.ItemsJson.Length > 100000 || !IsJson(request.ItemsJson))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["itemsJson"] = ["Provide a valid gallery JSON array (maximum 100 KB)."] });
    try
    {
        using var document = System.Text.Json.JsonDocument.Parse(request.ItemsJson);
        var root = document.RootElement;
        if (root.ValueKind != System.Text.Json.JsonValueKind.Array)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["itemsJson"] = ["Gallery content must be a JSON array."] });
        if (root.GetArrayLength() > 100)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["itemsJson"] = ["A gallery can contain at most 100 items."] });
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !item.TryGetProperty("id", out var idValue) || idValue.ValueKind != System.Text.Json.JsonValueKind.String ||
                !item.TryGetProperty("title", out var titleValue) || titleValue.ValueKind != System.Text.Json.JsonValueKind.String ||
                !item.TryGetProperty("imageUrl", out var imageValue) || imageValue.ValueKind != System.Text.Json.JsonValueKind.String ||
                !item.TryGetProperty("altText", out var altValue) || altValue.ValueKind != System.Text.Json.JsonValueKind.String ||
                !item.TryGetProperty("sortOrder", out var orderValue) || !orderValue.TryGetInt32(out var sortOrder))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["itemsJson"] = ["Each gallery item requires string id, title, imageUrl and altText fields plus an integer sortOrder."] });
            var id = idValue.GetString()?.Trim() ?? "";
            var title = titleValue.GetString()?.Trim() ?? "";
            var imageUrl = imageValue.GetString()?.Trim() ?? "";
            var altText = altValue.GetString()?.Trim() ?? "";
            if (id.Length is < 1 or > 80 || !ids.Add(id) || title.Length is < 1 or > 160 ||
                altText.Length is < 1 or > 500 || sortOrder < 0 ||
                imageUrl.Length > 2048 || !Uri.TryCreate(imageUrl, UriKind.Absolute, out var imageUri) ||
                imageUri.Scheme != Uri.UriSchemeHttps)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["itemsJson"] = ["Gallery items need unique IDs, descriptive text, non-negative order and valid HTTPS image URLs."] });
            if (item.TryGetProperty("caption", out var captionValue) &&
                (captionValue.ValueKind != System.Text.Json.JsonValueKind.String || (captionValue.GetString()?.Length ?? 0) > 500))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["itemsJson"] = ["Gallery captions must be text of at most 500 characters."] });
        }
    }
    catch (System.Text.Json.JsonException)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["itemsJson"] = ["Provide valid JSON."] });
    }
    var setting = await db.WebsiteSettings.SingleOrDefaultAsync(x => x.Key == "gallery.items");
    if (setting is null)
    {
        setting = new WebsiteSetting { Key = "gallery.items", ValueJson = request.ItemsJson, IsPublic = request.IsPublic };
        db.WebsiteSettings.Add(setting);
    }
    else
    {
        setting.ValueJson = request.ItemsJson;
        setting.IsPublic = request.IsPublic;
        setting.UpdatedAt = DateTimeOffset.UtcNow;
    }
    AddAudit(db, principal, "gallery.updated", "gallery", "gallery.items", new { setting.IsPublic });
    await db.SaveChangesAsync();
    return Results.Ok(new { setting.Key, setting.IsPublic, setting.UpdatedAt });
});

var adminTranslations = app.MapGroup("/api/v1/admin/translations").RequireAuthorization(Permissions.ViewContent).WithTags("Translation management");
adminTranslations.MapGet("/", async (SmpDbContext db) =>
{
    var setting = await db.WebsiteSettings.AsNoTracking().SingleOrDefaultAsync(x => x.Key == "site.translations");
    return Results.Ok(new { valueJson = setting?.ValueJson ?? "{}", isPublic = setting?.IsPublic ?? false, updatedAt = setting?.UpdatedAt });
});
adminTranslations.MapPut("/", async (SaveTranslationRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    if (string.IsNullOrWhiteSpace(request.ValueJson) || request.ValueJson.Length > 100000 || !IsJson(request.ValueJson))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["valueJson"] = ["Provide a valid translation JSON object (maximum 100 KB)."] });
    using var document = System.Text.Json.JsonDocument.Parse(request.ValueJson);
    if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["valueJson"] = ["Translation content must be a JSON object."] });
    var setting = await db.WebsiteSettings.SingleOrDefaultAsync(x => x.Key == "site.translations");
    if (setting is null)
    {
        setting = new WebsiteSetting { Key = "site.translations", ValueJson = request.ValueJson, IsPublic = request.IsPublic };
        db.WebsiteSettings.Add(setting);
    }
    else
    {
        setting.ValueJson = request.ValueJson;
        setting.IsPublic = request.IsPublic;
        setting.UpdatedAt = DateTimeOffset.UtcNow;
    }
    AddAudit(db, principal, "translations.updated", "translations", "site.translations", new { setting.IsPublic });
    await db.SaveChangesAsync();
    return Results.Ok(new { setting.Key, setting.IsPublic, setting.UpdatedAt });
});

var adminSettings = app.MapGroup("/api/v1/admin/settings").RequireAuthorization(Permissions.ManageSettings).WithTags("Website settings");
adminSettings.MapGet("/", async (SmpDbContext db) => Results.Ok(await db.WebsiteSettings.AsNoTracking().OrderBy(x => x.Key).Select(x => new { x.Key, x.ValueJson, x.IsPublic, x.UpdatedAt }).ToListAsync()));
adminSettings.MapPut("/{key}", async (string key, SaveWebsiteSettingRequest request, SmpDbContext db, ClaimsPrincipal principal) =>
{
    if (!System.Text.RegularExpressions.Regex.IsMatch(key, "^[a-z][a-z0-9_.-]{1,79}$") ||
        string.IsNullOrWhiteSpace(request.ValueJson) || request.ValueJson.Length > 20000 || !IsJson(request.ValueJson))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["setting"] = ["Provide a valid key and JSON value (maximum 20 KB)."] });
    var setting = await db.WebsiteSettings.SingleOrDefaultAsync(x => x.Key == key);
    if (setting is null) { setting = new WebsiteSetting { Key = key, ValueJson = request.ValueJson, IsPublic = request.IsPublic }; db.WebsiteSettings.Add(setting); }
    else { setting.ValueJson = request.ValueJson; setting.IsPublic = request.IsPublic; setting.UpdatedAt = DateTimeOffset.UtcNow; }
    AddAudit(db, principal, "website_setting.updated", "website_setting", key, new { key });
    await db.SaveChangesAsync();
    return Results.Ok(new { setting.Key, setting.UpdatedAt });
});
app.MapGet("/api/v1/settings/public", async (SmpDbContext db) =>
    Results.Ok(await db.WebsiteSettings.AsNoTracking().Where(x => x.IsPublic).OrderBy(x => x.Key).Select(x => new { x.Key, x.ValueJson }).ToListAsync()))
    .AllowAnonymous().WithTags("Public settings");

await BootstrapAsync(app);
app.Run();


static bool ValidText(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= max;
static bool IsJson(string value) { try { using var _ = System.Text.Json.JsonDocument.Parse(value); return true; } catch (System.Text.Json.JsonException) { return false; } }
static void AddAudit(SmpDbContext db, ClaimsPrincipal principal, string action, string entityType, string entityId, object details) =>
    db.AuditLogs.Add(new AuditLog { ActorUserId = ActorId(principal), Action = action, EntityType = entityType, EntityId = entityId, Details = System.Text.Json.JsonSerializer.Serialize(details) });

static Guid? ActorId(ClaimsPrincipal principal) => Guid.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id) ? id : null;

static async Task BootstrapAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<SmpDbContext>();
    if (await db.Database.CanConnectAsync())
    {
        await SeedCatalogAsync(db);
        await SeedRolePermissionsAsync(db);
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var email = config["BootstrapAdmin:Email"]?.Trim().ToLowerInvariant();
        var password = config["BootstrapAdmin:Password"];
        if (!string.IsNullOrWhiteSpace(email) && !string.IsNullOrWhiteSpace(password) && !await db.AdminUsers.AnyAsync())
        {
            var hasher = scope.ServiceProvider.GetRequiredService<PasswordHasher<AdminUser>>();
            var admin = new AdminUser { Email = email, FullName = config["BootstrapAdmin:FullName"] ?? "SMP Administrator", Role = "super_admin", PasswordHash = "pending" };
            admin.PasswordHash = hasher.HashPassword(admin, password);
            db.AdminUsers.Add(admin); await db.SaveChangesAsync();
        }
    }
}
static async Task SeedRolePermissionsAsync(SmpDbContext db)
{
    // Ensure every built-in role has its baseline permissions even when a prior
    // deployment seeded only a partial set. Preserve additional administrator-configured permissions.
    var existing = await db.RolePermissions.AsNoTracking()
        .Select(x => new { x.Role, x.Permission }).ToListAsync();
    var existingKeys = existing.Select(x => $"{x.Role}:{x.Permission}").ToHashSet(StringComparer.Ordinal);
    foreach (var role in Permissions.Roles)
    {
        foreach (var permission in Permissions.ForRole(role))
        {
            if (existingKeys.Add($"{role}:{permission}"))
                db.RolePermissions.Add(new RolePermission { Role = role, Permission = permission });
        }
    }
    await db.SaveChangesAsync();
}
static async Task SeedCatalogAsync(SmpDbContext db)
{
    var rows = new (string slug,string en,string ml,string summaryEn,string summaryMl)[]
    {
        ("insurance-services","Insurance Services","ഇൻഷുറൻസ് സേവനങ്ങൾ","Health, Life, General and Vehicle Insurance.","ആരോഗ്യ, ജീവൻ, ജനറൽ, വാഹന ഇൻഷുറൻസ്."),
        ("banking-financial-services","Banking & Financial Services","ബാങ്കിംഗ്, ധനകാര്യ സേവനങ്ങൾ","Micro ATM, AEPS, Aadhaar Pay and Money Transfer.","മൈക്രോ എടിഎം, AEPS, ആധാർ പേ, പണ കൈമാറ്റം."),
        ("telecom-recharge-services","Telecom & Recharge Services","ടെലികോം, റീചാർജ് സേവനങ്ങൾ","Mobile/DTH Recharge, SIM Activation, MNP and QR Activation.","മൊബൈൽ/DTH റീചാർജ്, സിം ആക്ടിവേഷൻ, MNP, QR ആക്ടിവേഷൻ."),
        ("digital-online-services","Digital & Online Services","ഡിജിറ്റൽ, ഓൺലൈൻ സേവനങ്ങൾ","Printing and Online Services.","പ്രിന്റിംഗ്, ഓൺലൈൻ സേവനങ്ങൾ."),
        ("travel-ticket-booking","Travel & Ticket Booking","യാത്ര, ടിക്കറ്റ് ബുക്കിംഗ്","Air, Bus and Train Ticket Booking.","വിമാന, ബസ്, ട്രെയിൻ ടിക്കറ്റ് ബുക്കിംഗ്."),
        ("hospitality-accommodation","Hospitality & Accommodation","ആതിഥ്യം, താമസസൗകര്യം","Resorts, Homestays, Houseboats, Tree Houses, Villas and Rooms.","റിസോർട്ടുകൾ, ഹോംസ്റ്റേകൾ, ഹൗസ്‌ബോട്ടുകൾ, ട്രീ ഹൗസുകൾ, വില്ലകൾ, മുറികൾ."),
        ("photography-event-management","Photography & Event Management","ഫോട്ടോഗ്രഫി, ഇവന്റ് മാനേജ്മെന്റ്","Photography, Videography, Event Management and Live Streaming.","ഫോട്ടോഗ്രഫി, വീഡിയോഗ്രഫി, ഇവന്റ് മാനേജ്മെന്റ്, ലൈവ് സ്ട്രീമിംഗ്."),
        ("technical-engineering-services","Technical & Engineering Services","സാങ്കേതിക, എഞ്ചിനീയറിംഗ് സേവനങ്ങൾ","Survey, Installation, Device Configuration and Engine Overhauling/Rebuilding.","സർവേ, ഇൻസ്റ്റാളേഷൻ, ഉപകരണ ക്രമീകരണം, എൻജിൻ ഓവർഹാളിംഗ്/റീബിൽഡിംഗ്."),
        ("transportation-tourism","Transportation & Tourism","ഗതാഗതം, ടൂറിസം","Tourist Bus, Taxi and Tour Guide Services.","ടൂറിസ്റ്റ് ബസ്, ടാക്സി, ടൂർ ഗൈഡ് സേവനങ്ങൾ."),
        ("brokerage-other-services","Brokerage & Other Services","ബ്രോക്കറേജ്, മറ്റ് സേവനങ്ങൾ","Brokerage and additional services.","ബ്രോക്കറേജ്, അധിക സേവനങ്ങൾ.")
    };
    foreach (var x in rows)
        if (!await db.ServiceCategories.AnyAsync(c => c.Slug == x.slug))
            db.ServiceCategories.Add(new ServiceCategory { Slug=x.slug, NameEn=x.en, NameMl=x.ml, SummaryEn=x.summaryEn, SummaryMl=x.summaryMl, SortOrder=Array.IndexOf(rows,x)+1, IsPublished=true });
    await db.SaveChangesAsync();

    var offerings = new (string category, string slug, string en, string ml)[]
    {
        ("insurance-services","health-insurance","Health Insurance","ആരോഗ്യ ഇൻഷുറൻസ്"),
        ("insurance-services","life-insurance","Life Insurance","ലൈഫ് ഇൻഷുറൻസ്"),
        ("insurance-services","general-insurance","General Insurance","ജനറൽ ഇൻഷുറൻസ്"),
        ("insurance-services","vehicle-insurance","Vehicle Insurance","വാഹന ഇൻഷുറൻസ്"),
        ("banking-financial-services","micro-atm","Micro ATM","മൈക്രോ എടിഎം"),
        ("banking-financial-services","aeps-withdrawal","AEPS Withdrawal","AEPS പണം പിൻവലിക്കൽ"),
        ("banking-financial-services","aadhaar-pay","Aadhaar Pay","ആധാർ പേ"),
        ("banking-financial-services","money-transfer","Money Transfer","പണ കൈമാറ്റം"),
        ("telecom-recharge-services","mobile-recharge","Mobile Recharge","മൊബൈൽ റീചാർജ്"),
        ("telecom-recharge-services","dth-recharge","DTH Recharge","DTH റീചാർജ്"),
        ("telecom-recharge-services","new-sim-activation","New SIM Activation","പുതിയ സിം ആക്ടിവേഷൻ"),
        ("telecom-recharge-services","mnp-services","MNP Services","MNP സേവനങ്ങൾ"),
        ("telecom-recharge-services","qr-code-activation","QR Code Activation","QR കോഡ് ആക്ടിവേഷൻ"),
        ("digital-online-services","printing-services","Printing Services","പ്രിന്റിംഗ് സേവനങ്ങൾ"),
        ("digital-online-services","online-services","Online Services","ഓൺലൈൻ സേവനങ്ങൾ"),
        ("travel-ticket-booking","air-ticket-booking","Air Ticket Booking","വിമാന ടിക്കറ്റ് ബുക്കിംഗ്"),
        ("travel-ticket-booking","bus-ticket-booking","Bus Ticket Booking","ബസ് ടിക്കറ്റ് ബുക്കിംഗ്"),
        ("travel-ticket-booking","train-ticket-booking","Train Ticket Booking","ട്രെയിൻ ടിക്കറ്റ് ബുക്കിംഗ്"),
        ("hospitality-accommodation","resorts","Resorts","റിസോർട്ടുകൾ"),
        ("hospitality-accommodation","homestays","Homestays","ഹോംസ്റ്റേകൾ"),
        ("hospitality-accommodation","houseboats","Houseboats","ഹൗസ്‌ബോട്ടുകൾ"),
        ("hospitality-accommodation","tree-houses","Tree Houses","ട്രീ ഹൗസുകൾ"),
        ("hospitality-accommodation","villas","Villas","വില്ലകൾ"),
        ("hospitality-accommodation","room-bookings","Room Bookings","മുറി ബുക്കിംഗ്"),
        ("photography-event-management","photography","Photography","ഫോട്ടോഗ്രഫി"),
        ("photography-event-management","videography","Videography","വീഡിയോഗ്രഫി"),
        ("photography-event-management","event-management","Event Management","ഇവന്റ് മാനേജ്മെന്റ്"),
        ("photography-event-management","live-streaming","Live Streaming","ലൈവ് സ്ട്രീമിംഗ്"),
        ("technical-engineering-services","survey-services","Survey Services","സർവേ സേവനങ്ങൾ"),
        ("technical-engineering-services","installation-services","Installation Services","ഇൻസ്റ്റാളേഷൻ സേവനങ്ങൾ"),
        ("technical-engineering-services","device-settings-configuration","Device Settings & Configuration","ഉപകരണ ക്രമീകരണവും കോൺഫിഗറേഷനും"),
        ("technical-engineering-services","engine-overhauling","Engine Overhauling","എൻജിൻ ഓവർഹാളിംഗ്"),
        ("technical-engineering-services","engine-rebuilding","Engine Rebuilding","എൻജിൻ റീബിൽഡിംഗ്"),
        ("transportation-tourism","tourist-bus-services","Tourist Bus Services","ടൂറിസ്റ്റ് ബസ് സേവനങ്ങൾ"),
        ("transportation-tourism","taxi-services","Taxi Services","ടാക്സി സേവനങ്ങൾ"),
        ("transportation-tourism","tour-guide-services","Tour Guide Services","ടൂർ ഗൈഡ് സേവനങ്ങൾ"),
        ("brokerage-other-services","brokerage-services","Brokerage Services","ബ്രോക്കറേജ് സേവനങ്ങൾ"),
        ("brokerage-other-services","additional-online-services","Additional Online Services","അധിക ഓൺലൈൻ സേവനങ്ങൾ"),
        ("brokerage-other-services","additional-offline-services","Additional Offline Services","അധിക ഓഫ്‌ലൈൻ സേവനങ്ങൾ")
    };
    var categories = await db.ServiceCategories.ToDictionaryAsync(x => x.Slug, x => x.Id);
    var existing = await db.ServiceOfferings.Select(x => new { x.CategoryId, x.Slug }).ToListAsync();
    foreach (var item in offerings)
    {
        var categoryId = categories[item.category];
        if (!existing.Any(x => x.CategoryId == categoryId && x.Slug == item.slug))
            db.ServiceOfferings.Add(new ServiceOffering
            {
                CategoryId = categoryId, Slug = item.slug, NameEn = item.en, NameMl = item.ml,
                SortOrder = offerings.Take(Array.FindIndex(offerings, x => x.category == item.category && x.slug == item.slug)).Count(x => x.category == item.category) + 1,
                IsPublished = true
            });
    }
    await db.SaveChangesAsync();
}

public sealed class SmpDbContext(DbContextOptions<SmpDbContext> options) : DbContext(options)
{
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>(); public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();
    public DbSet<ServiceOffering> ServiceOfferings => Set<ServiceOffering>(); public DbSet<Enquiry> Enquiries => Set<Enquiry>(); public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ContentPage> ContentPages => Set<ContentPage>(); public DbSet<WebsiteSetting> WebsiteSettings => Set<WebsiteSetting>(); public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        var u = b.Entity<AdminUser>(); u.ToTable("admin_users"); u.HasKey(x => x.Id); u.HasIndex(x => x.Email).IsUnique();
        u.Property(x => x.Id).HasColumnName("id"); u.Property(x => x.Email).HasColumnName("email").HasMaxLength(254);
        u.Property(x => x.FullName).HasColumnName("full_name").HasMaxLength(120); u.Property(x => x.PasswordHash).HasColumnName("password_hash");
        u.Property(x => x.Role).HasColumnName("role").HasMaxLength(40); u.Property(x => x.IsActive).HasColumnName("is_active");
        u.Property(x => x.CreatedAt).HasColumnName("created_at"); u.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        u.Property(x => x.LastLoginAt).HasColumnName("last_login_at"); u.Property(x => x.PasswordChangedAt).HasColumnName("password_changed_at");

        var c = b.Entity<ServiceCategory>(); c.ToTable("service_categories"); c.HasKey(x => x.Id); c.HasIndex(x => x.Slug).IsUnique();
        c.Property(x => x.Id).HasColumnName("id"); c.Property(x => x.Slug).HasColumnName("slug").HasMaxLength(100);
        c.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(160); c.Property(x => x.NameMl).HasColumnName("name_ml").HasMaxLength(160);
        c.Property(x => x.SummaryEn).HasColumnName("summary_en").HasMaxLength(1000); c.Property(x => x.SummaryMl).HasColumnName("summary_ml").HasMaxLength(1000);
        c.Property(x => x.IsPublished).HasColumnName("is_published"); c.Property(x => x.SortOrder).HasColumnName("sort_order");

        var s = b.Entity<ServiceOffering>(); s.ToTable("service_offerings"); s.HasKey(x => x.Id); s.HasIndex(x => new { x.CategoryId, x.Slug }).IsUnique();
        s.Property(x => x.Id).HasColumnName("id"); s.Property(x => x.CategoryId).HasColumnName("category_id");
        s.Property(x => x.Slug).HasColumnName("slug").HasMaxLength(100); s.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(160);
        s.Property(x => x.NameMl).HasColumnName("name_ml").HasMaxLength(160); s.Property(x => x.IsPublished).HasColumnName("is_published");
        s.Property(x => x.SortOrder).HasColumnName("sort_order");
        s.HasOne(x => x.Category).WithMany(x => x.Services).HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Cascade);

        var e = b.Entity<Enquiry>(); e.ToTable("enquiries"); e.HasKey(x => x.Id); e.HasIndex(x => new { x.Status, x.CreatedAt });
        e.Property(x => x.Id).HasColumnName("id"); e.Property(x => x.Name).HasColumnName("name").HasMaxLength(100);
        e.Property(x => x.Email).HasColumnName("email").HasMaxLength(254); e.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(32);
        e.Property(x => x.CategoryId).HasColumnName("category_id"); e.Property(x => x.ServiceId).HasColumnName("service_id");
        e.Property(x => x.PreferredContactMethod).HasColumnName("preferred_contact_method").HasMaxLength(20);
        e.Property(x => x.Message).HasColumnName("message").HasMaxLength(1000); e.Property(x => x.Status).HasColumnName("status").HasMaxLength(40);
        e.Property(x => x.ConsentAt).HasColumnName("consent_at"); e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.Property(x => x.UpdatedAt).HasColumnName("updated_at"); e.Property(x => x.InternalNotes).HasColumnName("internal_notes").HasMaxLength(4000);

        var cp = b.Entity<ContentPage>(); cp.ToTable("content_pages"); cp.HasKey(x => x.Id); cp.HasIndex(x => x.Slug).IsUnique();
        cp.Property(x => x.Id).HasColumnName("id"); cp.Property(x => x.Slug).HasColumnName("slug").HasMaxLength(100);
        cp.Property(x => x.Title).HasColumnName("title").HasMaxLength(180); cp.Property(x => x.ContentJson).HasColumnName("content_json").HasColumnType("jsonb");
        cp.Property(x => x.IsPublished).HasColumnName("is_published"); cp.Property(x => x.CreatedAt).HasColumnName("created_at"); cp.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        var rp = b.Entity<RolePermission>(); rp.ToTable("role_permissions"); rp.HasKey(x => new { x.Role, x.Permission }); rp.Property(x => x.Role).HasColumnName("role").HasMaxLength(40); rp.Property(x => x.Permission).HasColumnName("permission").HasMaxLength(100);
        var ws = b.Entity<WebsiteSetting>(); ws.ToTable("website_settings"); ws.HasKey(x => x.Key);
        ws.Property(x => x.Key).HasColumnName("key").HasMaxLength(80); ws.Property(x => x.ValueJson).HasColumnName("value_json").HasColumnType("jsonb");
        ws.Property(x => x.IsPublic).HasColumnName("is_public"); ws.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        var sess = b.Entity<AuthSession>(); sess.ToTable("auth_sessions"); sess.HasKey(x => x.Id);
        sess.HasIndex(x => x.RefreshTokenHash).IsUnique();
        sess.HasIndex(x => new { x.UserId, x.ExpiresAt }).HasDatabaseName("ix_auth_sessions_user_active");
        sess.HasIndex(x => x.FamilyId).HasDatabaseName("ix_auth_sessions_family");
        sess.HasIndex(x => x.ExpiresAt).HasDatabaseName("ix_auth_sessions_expiry");
        sess.Property(x => x.Id).HasColumnName("id");
        sess.Property(x => x.UserId).HasColumnName("user_id");
        sess.Property(x => x.FamilyId).HasColumnName("family_id");
        sess.Property(x => x.RefreshTokenHash).HasColumnName("refresh_token_hash").HasMaxLength(64).IsFixedLength();
        sess.Property(x => x.CreatedAt).HasColumnName("created_at");
        sess.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        sess.Property(x => x.RevokedAt).HasColumnName("revoked_at");
        sess.Property(x => x.ReplacedBySessionId).HasColumnName("replaced_by_session_id");
        sess.Property(x => x.RevokeReason).HasColumnName("revoke_reason").HasMaxLength(80);
        sess.Property(x => x.CreatedIp).HasColumnName("created_ip").HasMaxLength(45);
        sess.Property(x => x.UserAgent).HasColumnName("user_agent").HasMaxLength(512);
        sess.HasOne<AdminUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        sess.HasOne<AuthSession>().WithMany().HasForeignKey(x => x.ReplacedBySessionId).OnDelete(DeleteBehavior.SetNull);

        var a = b.Entity<AuditLog>(); a.ToTable("audit_logs"); a.HasKey(x => x.Id); a.HasIndex(x => x.CreatedAt);
        a.Property(x => x.Id).HasColumnName("id"); a.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
        a.Property(x => x.Action).HasColumnName("action").HasMaxLength(100); a.Property(x => x.EntityType).HasColumnName("entity_type").HasMaxLength(100);
        a.Property(x => x.EntityId).HasColumnName("entity_id").HasMaxLength(100); a.Property(x => x.Details).HasColumnName("details").HasColumnType("jsonb");
        a.Property(x => x.CreatedAt).HasColumnName("created_at");
    }
}
public sealed class AuthSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid FamilyId { get; set; } = Guid.NewGuid();
    public required string RefreshTokenHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedBySessionId { get; set; }
    public string? RevokeReason { get; set; }
    public string? CreatedIp { get; set; }
    public string? UserAgent { get; set; }
}
public sealed class AdminUser { public Guid Id {get;set;}=Guid.NewGuid(); public required string Email {get;set;} public required string FullName {get;set;} public required string PasswordHash {get;set;} public string Role {get;set;}="content_editor"; public bool IsActive {get;set;}=true; public DateTimeOffset CreatedAt {get;set;}=DateTimeOffset.UtcNow; public DateTimeOffset UpdatedAt {get;set;}=DateTimeOffset.UtcNow; public DateTimeOffset? LastLoginAt {get;set;} public DateTimeOffset? PasswordChangedAt {get;set;} }
public sealed class ServiceCategory { public Guid Id {get;set;}=Guid.NewGuid(); public required string Slug {get;set;} public required string NameEn {get;set;} public required string NameMl {get;set;} public required string SummaryEn {get;set;} public required string SummaryMl {get;set;} public bool IsPublished {get;set;}=true; public int SortOrder {get;set;} public List<ServiceOffering> Services {get;set;}=[]; }
public sealed class ServiceOffering { public Guid Id {get;set;}=Guid.NewGuid(); public Guid CategoryId {get;set;} public ServiceCategory? Category {get;set;} public required string Slug {get;set;} public required string NameEn {get;set;} public required string NameMl {get;set;} public bool IsPublished {get;set;}=true; public int SortOrder {get;set;} }
public static class EnquiryStatuses { public static readonly string[] All=["new","in_progress","awaiting_customer","resolved","closed"]; }
public sealed class Enquiry { public Guid Id {get;set;}=Guid.NewGuid(); public required string Name {get;set;} public string? Email {get;set;} public required string Phone {get;set;} public Guid CategoryId {get;set;} public Guid? ServiceId {get;set;} public required string PreferredContactMethod {get;set;} public required string Message {get;set;} public string Status {get;set;}="new"; public DateTimeOffset ConsentAt {get;set;} public DateTimeOffset CreatedAt {get;set;}=DateTimeOffset.UtcNow; public DateTimeOffset UpdatedAt {get;set;}=DateTimeOffset.UtcNow; public string? InternalNotes {get;set;} }
public sealed class AuditLog { public Guid Id {get;set;}=Guid.NewGuid(); public Guid? ActorUserId {get;set;} public required string Action {get;set;} public required string EntityType {get;set;} public required string EntityId {get;set;} public string? Details {get;set;} public DateTimeOffset CreatedAt {get;set;}=DateTimeOffset.UtcNow; }
public sealed class ContentPage { public Guid Id {get;set;}=Guid.NewGuid(); public required string Slug {get;set;} public required string Title {get;set;} public required string ContentJson {get;set;} public bool IsPublished {get;set;} public DateTimeOffset CreatedAt {get;set;}=DateTimeOffset.UtcNow; public DateTimeOffset UpdatedAt {get;set;}=DateTimeOffset.UtcNow; }
public sealed class RolePermission { public required string Role {get;set;} public required string Permission {get;set;} }
public sealed class WebsiteSetting { public required string Key {get;set;} public required string ValueJson {get;set;} public bool IsPublic {get;set;} public DateTimeOffset UpdatedAt {get;set;}=DateTimeOffset.UtcNow; }
public static class Permissions
{
    public const string ManageUsers="manage_users", ManageRoles="manage_roles", ManageCategories="manage_service_categories", ManageServices="manage_services", ManageEnquiries="manage_enquiries", ManageGallery="manage_gallery", ViewContent="view_content_management", ManageSettings="manage_website_settings", ViewAuditLogs="view_audit_logs";
    public static readonly string[] All=[ManageUsers,ManageRoles,ManageCategories,ManageServices,ManageEnquiries,ManageGallery,ViewContent,ManageSettings,ViewAuditLogs];
    public static readonly string[] Roles=["super_admin","admin","content_editor"];
    public static IReadOnlyCollection<string> ForRole(string role)=>role switch { "super_admin"=>All, "admin"=>[ManageCategories,ManageServices,ManageEnquiries,ManageGallery,ViewContent,ViewAuditLogs], "content_editor"=>[ViewContent], _=>[] };
    public static bool IsKnownRole(string role)=>role is "super_admin" or "admin" or "content_editor";
}
public sealed record LoginRequest(string Email,string Password);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public sealed record CreateAdminUserRequest(string FullName,string Email,string Password,string Role);
public sealed record SetUserStatusRequest(bool IsActive);
public sealed record SubmitEnquiryRequest(string Name,string? Email,string Phone,string CategorySlug,string? ServiceSlug,string PreferredContactMethod,string Message,bool Consent);
public sealed record UpdateEnquiryRequest(string Status,string? InternalNotes);

public sealed record SaveCategoryRequest(string Slug, string NameEn, string NameMl, string SummaryEn, string SummaryMl, bool IsPublished, int SortOrder);
public sealed record SaveServiceRequest(string CategoryId, string Slug, string NameEn, string NameMl, bool IsPublished, int SortOrder);
public sealed record SetUserRoleRequest(string Role);
public sealed record UpdateRolePermissionsRequest(string[] Permissions);
public sealed record SaveContentPageRequest(string Title, string ContentJson, bool IsPublished);
public sealed record SaveWebsiteSettingRequest(string ValueJson, bool IsPublic);
public sealed record SaveGalleryRequest(string ItemsJson, bool IsPublic);
public sealed record SaveTranslationRequest(string ValueJson, bool IsPublic);
