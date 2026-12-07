using Microsoft.EntityFrameworkCore;
using Rana.Api.Features.Auth;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Features.Sessions;

/// <summary>로그인 세션을 만들고, 요청마다 살아 있는지 확인하고, 끝낸다. HTTP는 모른다.</summary>
public sealed class SessionService(RanaDbContext db, TimeProvider time)
{
    public static readonly TimeSpan WebLifetime = TimeSpan.FromDays(14);

    /// <summary>
    /// 웹 세션은 쓸 때마다 14일씩 밀리지만 로그인한 때부터 이 기간을 넘지 않는다. 훔친 쿠키를 가끔씩 써서 영원히 살려 두지 못하게 한다 (사용자 결정, 2026-12-07).
    /// 데스크톱과 앱은 상한이 없다 (사용자 결정, 2026-12-07). 갱신 토큰만 훔쳐 정상 기기와 함께 쓰면 재사용 탐지에 걸리지만,
    /// 기기를 통째로 잃었으면 훔친 쪽 혼자 갱신하므로 탐지되지 않는다. 그때는 기기 목록에서 끊거나 비밀번호를 바꾸어 막는다.
    /// </summary>
    public static readonly TimeSpan WebMaxLifetime = TimeSpan.FromDays(90);

    /// <summary>끝난(폐기되었거나 만료된) 세션 행을 지우기 전에 남겨 두는 기간.</summary>
    public static readonly TimeSpan EndedRetention = TimeSpan.FromDays(30);

    /// <summary>마지막 사용 시각을 이보다 자주 새로 쓰지 않는다 (SQLite 쓰기를 줄이려는 것).</summary>
    public static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);

    private const int UserAgentMaxLength = 512;

    public async Task<UserSession> CreateAsync(User user, ClientKind client, string? clientName, string? userAgent, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var session = new UserSession
        {
            UserId = user.Id,
            Client = client,
            ClientName = clientName,
            UserAgent = userAgent is { Length: > UserAgentMaxLength } ? userAgent[..UserAgentMaxLength] : userAgent,
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = now + (client == ClientKind.Web ? WebLifetime : TokenService.RefreshTokenLifetime),
        };
        db.Sessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        return session;
    }

    /// <summary>
    /// 요청마다 부른다. 사용자가 삭제되지 않았고, 발급 때의 securityStamp가 지금 값과 같고, 세션이 폐기되지도 만료되지도 않았는지
    /// 한 쿼리로 본다. 살아 있으면 몇 분에 한 번 마지막 사용 시각을 새로 쓰고, 웹 세션은 만료를 14일 뒤로 미룬다 (로그인한 때부터 90일까지만).
    /// </summary>
    public async Task<bool> ValidateAsync(Guid userId, string securityStamp, Guid sessionId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var session = await db.Sessions
            .Where(s => s.Id == sessionId && s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > now
                && db.Users.Any(u => u.Id == userId && u.DeletedAt == null && u.SecurityStamp == securityStamp))
            .Select(s => new { s.LastSeenAt, s.Client, s.CreatedAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (session is null)
        {
            return false;
        }

        if (now - session.LastSeenAt >= TouchInterval)
        {
            var touched = db.Sessions.Where(s => s.Id == sessionId);
            if (session.Client == ClientKind.Web)
            {
                var slid = now + WebLifetime;
                var cap = session.CreatedAt + WebMaxLifetime;
                var expiresAt = slid < cap ? slid : cap;
                await touched.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, now).SetProperty(x => x.ExpiresAt, expiresAt), cancellationToken);
            }
            else
            {
                await touched.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, now), cancellationToken);
            }
        }

        return true;
    }

    /// <summary>그 사용자의 세션일 때만 끝낸다. 끝낸 것이 있으면 true.</summary>
    public async Task<bool> RevokeAsync(Guid sessionId, Guid userId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        DateTime? revokedAt = now;
        var revoked = await db.Sessions
            .Where(s => s.Id == sessionId && s.UserId == userId && s.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, revokedAt), cancellationToken);
        await db.RefreshTokens
            .Where(t => t.SessionId == sessionId && t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, revokedAt), cancellationToken);
        return revoked > 0;
    }

    /// <summary>
    /// 그 사용자의 세션을 모두 끝낸다. 비밀번호 변경, 일회용 비밀번호 재발급, 도난 판정 때 부른다.
    /// securityStamp를 바꾸는 것만으로도 세션은 끊기지만, 기기 목록과 갱신 토큰을 정리하려고 행도 폐기한다.
    /// 웹에서 비밀번호를 바꾼 경우처럼 지금 세션은 남길 때 except를 준다.
    /// </summary>
    public async Task RevokeAllAsync(Guid userId, Guid? except, CancellationToken cancellationToken)
    {
        DateTime? revokedAt = time.GetUtcNow().UtcDateTime;
        var sessions = db.Sessions.Where(s => s.UserId == userId && s.RevokedAt == null);
        var tokens = db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null);
        if (except is { } kept)
        {
            sessions = sessions.Where(s => s.Id != kept);
            tokens = tokens.Where(t => t.SessionId != kept);
        }

        await sessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, revokedAt), cancellationToken);
        await tokens.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, revokedAt), cancellationToken);
    }

    /// <summary>
    /// 쌓이기만 하는 행을 지운다. SessionCleanupService가 하루에 한 번 부른다.
    /// <list type="bullet">
    /// <item>끝난 지 30일이 지난 세션. 그 세션의 갱신 토큰은 FK cascade로 함께 지워진다.</item>
    /// <item>만료된 갱신 토큰. 데스크톱 하나가 15분마다 갱신해 하루에 약 96행씩 쌓인다.
    /// 교체되었지만 아직 만료되지 않은 토큰은 재사용(도난) 탐지에 필요해 남긴다. 만료된 토큰은 탐지에 쓰지 않으므로 지워도 된다.</item>
    /// </list>
    /// </summary>
    public async Task<(int Sessions, int RefreshTokens)> PurgeAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var cutoff = now - EndedRetention;
        var sessions = await db.Sessions
            .Where(s => s.RevokedAt < cutoff || s.ExpiresAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
        var tokens = await db.RefreshTokens
            .Where(t => t.ExpiresAt < now)
            .ExecuteDeleteAsync(cancellationToken);
        return (sessions, tokens);
    }

    /// <summary>살아 있는 세션 목록. 최근에 쓴 것부터.</summary>
    public async Task<IReadOnlyList<UserSession>> ListActiveAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return await db.Sessions
            .Where(s => s.UserId == userId && s.RevokedAt == null && s.ExpiresAt > now)
            .OrderByDescending(s => s.LastSeenAt)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }
}
