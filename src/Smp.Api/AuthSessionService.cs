using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

public sealed class AuthSessionService(SmpDbContext db)
{
    private static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(14);

    public static string CreateOpaqueToken()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string HashToken(string token)
        => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    public async Task<(AuthSession Session, string RawToken)> CreateAsync(
        AdminUser user, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        var rawToken = CreateOpaqueToken();
        var now = DateTimeOffset.UtcNow;
        var session = new AuthSession
        {
            UserId = user.Id,
            FamilyId = Guid.NewGuid(),
            RefreshTokenHash = HashToken(rawToken),
            CreatedAt = now,
            ExpiresAt = now.Add(RefreshLifetime),
            CreatedIp = Limit(ipAddress, 45),
            UserAgent = Limit(userAgent, 512)
        };
        db.AuthSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        return (session, rawToken);
    }

    public async Task<SessionRotationResult> RotateAsync(
        string rawToken, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken) || rawToken.Length > 256)
            return SessionRotationResult.Failed;

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var hash = HashToken(rawToken);
        var current = await db.AuthSessions
            .FromSqlInterpolated($"SELECT * FROM auth_sessions WHERE refresh_token_hash = {hash} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

        if (current is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return SessionRotationResult.Failed;
        }

        var now = DateTimeOffset.UtcNow;
        if (current.RevokedAt is not null)
        {
            // A consumed token presented again is replay. Revoke every descendant in its family.
            await db.AuthSessions.Where(x => x.FamilyId == current.FamilyId && x.RevokedAt == null)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.RevokedAt, now)
                    .SetProperty(x => x.RevokeReason, "refresh_replay"), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return SessionRotationResult.Failed;
        }

        if (current.ExpiresAt <= now)
        {
            current.RevokedAt = now;
            current.RevokeReason = "expired";
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return SessionRotationResult.Failed;
        }

        var user = await db.AdminUsers.SingleOrDefaultAsync(x => x.Id == current.UserId, cancellationToken);
        if (user is null || !user.IsActive)
        {
            current.RevokedAt = now;
            current.RevokeReason = "account_inactive";
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return SessionRotationResult.Failed;
        }

        var nextRawToken = CreateOpaqueToken();
        var next = new AuthSession
        {
            UserId = current.UserId,
            FamilyId = current.FamilyId,
            RefreshTokenHash = HashToken(nextRawToken),
            CreatedAt = now,
            ExpiresAt = now.Add(RefreshLifetime),
            CreatedIp = Limit(ipAddress, 45),
            UserAgent = Limit(userAgent, 512)
        };
        db.AuthSessions.Add(next);
        current.RevokedAt = now;
        current.RevokeReason = "rotated";
        current.ReplacedBySessionId = next.Id;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SessionRotationResult(true, user, next, nextRawToken);
    }

    public async Task<bool> RevokeAsync(string rawToken, string reason = "logout", CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken) || rawToken.Length > 256) return false;
        var hash = HashToken(rawToken);
        var now = DateTimeOffset.UtcNow;
        var changed = await db.AuthSessions.Where(x => x.RefreshTokenHash == hash && x.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.RevokedAt, now)
                .SetProperty(x => x.RevokeReason, reason), cancellationToken);
        return changed == 1;
    }

    private static string? Limit(string? value, int max)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(value.Trim().Length, max)];
}

public sealed record SessionRotationResult(bool Succeeded, AdminUser? User = null, AuthSession? Session = null, string? RawToken = null)
{
    public static SessionRotationResult Failed { get; } = new(false);
}
