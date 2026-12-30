using Microsoft.EntityFrameworkCore;
using System.IdentityModel.Tokens.Jwt;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

public static class AuthSessionEndpoints
{
    public static WebApplication MapAuthSessionEndpoints(
        this WebApplication app, string issuer, string audience, string signingKey, IConfiguration configuration)
    {
        var auth = app.MapGroup("/api/v1/auth").AllowAnonymous().RequireRateLimiting("auth").WithTags("Authentication");

        auth.MapPost("/refresh", async (HttpContext context, AuthSessionService sessions, SmpDbContext db, CancellationToken ct) =>
        {
            if (!HasAllowedOrigin(context, configuration)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!context.Request.Cookies.TryGetValue(AuthRefreshCookie.Name, out var rawToken) || string.IsNullOrWhiteSpace(rawToken))
                return Results.Unauthorized();

            var rotated = await sessions.RotateAsync(rawToken, context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString(), ct);
            if (!rotated.Succeeded || rotated.User is null || rotated.RawToken is null)
            {
                AuthRefreshCookie.Clear(context, configuration);
                return Results.Unauthorized();
            }

            var user = rotated.User;
            var permissions = await db.RolePermissions.AsNoTracking().Where(x => x.Role == user.Role)
                .Select(x => x.Permission).OrderBy(x => x).ToArrayAsync(ct);
            var expiresAt = DateTimeOffset.UtcNow.AddMinutes(30);
            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new(JwtRegisteredClaimNames.Email, user.Email),
                new("name", user.FullName),
                new("role", user.Role),
                new("pwdv", user.PasswordChangedAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "0")
            };
            claims.AddRange(permissions.Select(x => new Claim("permission", x)));
            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
            var jwt = new JwtSecurityToken(issuer, audience, claims, DateTime.UtcNow, expiresAt.UtcDateTime,
                new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

            AuthRefreshCookie.Set(context, rotated.RawToken, rotated.Session!.ExpiresAt, configuration);
            return Results.Ok(new
            {
                accessToken = new JwtSecurityTokenHandler().WriteToken(jwt),
                tokenType = "Bearer",
                expiresAt,
                user = new { id = user.Id, user.FullName, user.Email, user.Role, permissions }
            });
        });

        auth.MapPost("/logout", async (HttpContext context, AuthSessionService sessions, CancellationToken ct) =>
        {
            if (!HasAllowedOrigin(context, configuration)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (context.Request.Cookies.TryGetValue(AuthRefreshCookie.Name, out var rawToken) && !string.IsNullOrWhiteSpace(rawToken))
                await sessions.RevokeAsync(rawToken, "logout", ct);
            AuthRefreshCookie.Clear(context, configuration);
            return Results.NoContent();
        });

        return app;
    }

    private static bool HasAllowedOrigin(HttpContext context, IConfiguration configuration)
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origin) || !Uri.TryCreate(origin, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp) ||
            parsed.GetLeftPart(UriPartial.Authority) != origin)
            return false;
        var allowed = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        return allowed.Any(x => string.Equals(x.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase));
    }
}

public static class AuthRefreshCookie
{
    public const string Name = "smp_refresh";

    public static void Set(HttpContext context, string token, DateTimeOffset expiresAt, IConfiguration configuration)
    {
        context.Response.Cookies.Append(Name, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = configuration.GetValue<bool?>("AuthCookies:Secure") ?? true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = expiresAt,
            IsEssential = true
        });
    }

    public static void Clear(HttpContext context, IConfiguration configuration)
    {
        context.Response.Cookies.Delete(Name, new CookieOptions
        {
            HttpOnly = true,
            Secure = configuration.GetValue<bool?>("AuthCookies:Secure") ?? true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            IsEssential = true
        });
    }
}
