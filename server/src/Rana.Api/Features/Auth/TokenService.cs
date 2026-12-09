using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Sessions;
using Rana.Core.Entities;
using Rana.Core.Security;
using Rana.Data;

namespace Rana.Api.Features.Auth;

public sealed record TokenPair(string AccessToken, string RefreshToken, int ExpiresIn);

/// <summary>
/// 데스크톱과 앱의 토큰. 액세스 토큰은 15분짜리 JWT, 갱신 토큰은 30일짜리 무작위 값이며 쓸 때마다 새것으로 바꾼다.
/// </summary>
public sealed class TokenService(RanaDbContext db, SessionService sessions, AuditWriter audit, JwtSettings jwt, TimeProvider time)
{
    public static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(30);

    // 2026-12-07 정상 재시도로 보는 창을 30초로 정하고, 그 안의 도난은 놓치는 대가를 받아들임.
    /// <summary>
    /// 교체된 지 이 시간 안에 옛 토큰이 다시 오면, 갱신 응답을 잃은 클라이언트의 정상 재시도로 보고 거절만 한다.
    /// 그보다 늦게 오면 도난으로 본다. 대가로 이 창 안에서는 도난을 알아채지 못한다.
    /// </summary>
    public static readonly TimeSpan ReplayGracePeriod = TimeSpan.FromSeconds(30);

    private static readonly JsonWebTokenHandler Handler = new();

    /// <summary>
    /// 로그인한 세션에 갱신 토큰과 액세스 토큰을 발급한다. 갱신 토큰은 더하기만 하고 저장은 부르는 쪽이 한다
    /// (세션, 로그인 기록과 같은 SaveChanges에서 저장해, 토큰 저장이 실패했을 때 쓸 수 없는 세션이 남지 않게).
    /// </summary>
    public TokenPair Add(User user, UserSession session)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var (stored, refreshToken) = NewRefreshToken(user.Id, session.Id, user.SecurityStamp, session.ClientName, now);
        db.RefreshTokens.Add(stored);
        return new TokenPair(CreateAccessToken(user, session.Id, now), refreshToken, (int)JwtSettings.AccessTokenLifetime.TotalSeconds);
    }

    /// <summary>
    /// 갱신 토큰을 새것으로 바꾼다.
    /// <list type="bullet">
    /// <item>이미 갱신에 쓰여 새 토큰으로 바뀐 토큰이 다시 오면 RejectReplayAsync의 규칙을 따른다:
    /// 30초 안의 재시도, 만료된 토큰, 이미 끝난 세션의 토큰은 거절만 하고, 그 밖에는 도난으로 보고 사용자의 세션을 모두 끝낸다.</item>
    /// <item>로그아웃, 비밀번호 변경, 일회용 비밀번호 재발급으로 끝난 토큰과, 세션이 끝난 토큰은 거절만 한다. 오래된 기기가 깨어나도 다른 기기의 세션은 그대로다.</item>
    /// <item>토큰에 새긴 securityStamp가 사용자의 지금 값과 다르면 거절한다. 전체 폐기와 겹쳐 살아남은 토큰도 여기서 막힌다.</item>
    /// <item>같은 토큰으로 동시에 갱신하면 하나만 이긴다. 진 쪽은 위의 재사용 규칙을 따른다.</item>
    /// </list>
    /// </summary>
    public async Task<ServiceResult<(User User, TokenPair Tokens)>> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var hash = SecureTokens.Hash(refreshToken);
        var stored = await db.RefreshTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (stored is null)
        {
            return InvalidRefreshToken;
        }

        if (stored.ReplacedById is not null)
        {
            return await RejectReplayAsync(stored, now, cancellationToken);
        }

        if (stored.RevokedAt is not null || stored.ExpiresAt <= now)
        {
            return InvalidRefreshToken;
        }

        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == stored.UserId && u.DeletedAt == null, cancellationToken);
        if (user is null || user.SecurityStamp != stored.SecurityStamp)
        {
            return InvalidRefreshToken;
        }

        var session = await db.Sessions.SingleOrDefaultAsync(
            s => s.Id == stored.SessionId && s.RevokedAt == null && s.ExpiresAt > now,
            cancellationToken);
        if (session is null)
        {
            return InvalidRefreshToken;
        }

        // 아직 아무도 바꾸지 않았을 때만 이 토큰을 바꾼다. 읽은 뒤 저장하는 방식은 동시에 온 두 요청이 모두 성공해 버린다.
        // 선점과 새 토큰 저장은 한 트랜잭션이다. 그 사이에 요청이 끊겨도 옛 토큰이 "바뀌었는데 새 토큰은 없는" 상태로 남지 않는다.
        var (next, nextToken) = NewRefreshToken(user.Id, session.Id, stored.SecurityStamp, stored.ClientName, now);
        DateTime? revokedAt = now;
        Guid? replacedById = next.Id;
        int claimed;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            claimed = await db.RefreshTokens
                .Where(t => t.Id == stored.Id && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(t => t.RevokedAt, revokedAt)
                    .SetProperty(t => t.ReplacedById, replacedById), cancellationToken);
            if (claimed == 1)
            {
                db.RefreshTokens.Add(next);
                // 갱신할 때마다 세션을 30일 뒤로 미룬다.
                session.LastSeenAt = now;
                session.ExpiresAt = now + RefreshTokenLifetime;
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
        }

        if (claimed != 1)
        {
            // 진 이유를 다시 본다. 다른 갱신에 졌으면(교체됨) 재사용 규칙을 따르고, 로그아웃이나 비밀번호 변경과 겹쳐 졌으면 거절만 한다.
            var current = await db.RefreshTokens.AsNoTracking().SingleAsync(t => t.Id == stored.Id, cancellationToken);
            return current.ReplacedById is not null
                ? await RejectReplayAsync(current, now, cancellationToken)
                : InvalidRefreshToken;
        }

        return (user, new TokenPair(CreateAccessToken(user, session.Id, now), nextToken, (int)JwtSettings.AccessTokenLifetime.TotalSeconds));
    }

    /// <summary>
    /// 교체된 토큰이 다시 왔을 때. 도난으로 보고 사용자의 세션을 모두 끝내는 것은 네 조건을 모두 만족할 때뿐이다.
    /// <list type="bullet">
    /// <item>교체된 지 30초가 지났다. 그 안이면 갱신 응답을 잃은 클라이언트의 정상 재시도로 본다.</item>
    /// <item>토큰이 아직 만료되지 않았다.</item>
    /// <item>토큰의 세션이 아직 살아 있다. 로그아웃이나 기기 목록에서 끊은 세션이면 훔친 쪽의 토큰도 이미 죽었으니 거절만 한다.
    /// 그러지 않으면 수상한 기기를 끊은 사용자가, 그 기기의 옛 토큰을 가진 사람에게 다른 기기까지 모두 로그아웃당한다.</item>
    /// <item>토큰에 새긴 securityStamp가 사용자의 지금 값과 같다. 즉 이 토큰의 가족이 아직 살아 있다.</item>
    /// </list>
    /// 나머지는 거절만 한다. 그러지 않으면 몇 달 전의 교체된 토큰 하나로 인증 없이 사용자를 몇 번이고 로그아웃시킬 수 있다.
    /// 첫 판정이 securityStamp를 바꾸므로 같은 토큰을 다시 보내도 경보는 한 번만 울린다.
    /// </summary>
    private async Task<ServiceError> RejectReplayAsync(RefreshToken replayed, DateTime now, CancellationToken cancellationToken)
    {
        if (replayed.RevokedAt is { } replacedAt && now - replacedAt <= ReplayGracePeriod)
        {
            return InvalidRefreshToken;
        }

        if (replayed.ExpiresAt <= now)
        {
            return InvalidRefreshToken;
        }

        var familyAlive = await db.Sessions.AnyAsync(
            s => s.Id == replayed.SessionId && s.RevokedAt == null && s.ExpiresAt > now
                && db.Users.Any(u => u.Id == replayed.UserId && u.DeletedAt == null && u.SecurityStamp == replayed.SecurityStamp),
            cancellationToken);
        if (!familyAlive)
        {
            return InvalidRefreshToken;
        }

        await EndAllSessionsAsync(replayed.UserId, replayed.SessionId);
        return InvalidRefreshToken;
    }

    /// <summary>
    /// 도난으로 보았을 때. securityStamp를 갈아 쿠키, 액세스 토큰, 갱신 토큰을 모두 끝내고, 세션과 갱신 토큰도 폐기해 정리한다.
    /// 갱신 토큰 폐기(UPDATE)만으로는 진행 중인 갱신이 넣는 새 토큰을 놓칠 수 있지만, 그 토큰에는 옛 stamp가 새겨져 있어 다음 갱신에서 막힌다.
    /// 보안 조치라 요청이 끊겨도 끝까지 가도록 취소를 받지 않는다. stamp 변경, 폐기, 감사 기록은 한 트랜잭션이다.
    /// 토큰을 낸 쪽은 누군지 알 수 없으니 행위자는 익명이고, 기록에는 토큰이 아니라 그 토큰의 세션 id를 남긴다.
    /// </summary>
    private async Task EndAllSessionsAsync(Guid userId, Guid replayedSessionId)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
        var newStamp = Guid.NewGuid().ToString("N");
        await db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, newStamp), CancellationToken.None);
        var ended = await sessions.RevokeAllAsync(userId, except: null, CancellationToken.None);
        await audit.WriteAsync(new AuditEntry(
            AuditEvents.RefreshTokenReused,
            AuditTargets.User,
            userId,
            new { replayedSessionId, endedSessions = ended },
            Actor: AuditActor.Anonymous), CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
    }

    private static (RefreshToken Stored, string Token) NewRefreshToken(Guid userId, Guid sessionId, string securityStamp, string? clientName, DateTime now)
    {
        var token = SecureTokens.Create();
        return (new RefreshToken
        {
            UserId = userId,
            SessionId = sessionId,
            TokenHash = SecureTokens.Hash(token),
            SecurityStamp = securityStamp,
            ClientName = clientName,
            CreatedAt = now,
            ExpiresAt = now + RefreshTokenLifetime,
        }, token);
    }

    private string CreateAccessToken(User user, Guid sessionId, DateTime now) =>
        Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = JwtSettings.Issuer,
            Audience = JwtSettings.Audience,
            Subject = new ClaimsIdentity(
            [
                new Claim(RanaClaims.Subject, user.Id.ToString()),
                new Claim(RanaClaims.SecurityStamp, user.SecurityStamp),
                new Claim(RanaClaims.SessionId, sessionId.ToString()),
            ]),
            IssuedAt = now,
            NotBefore = now,
            Expires = now + JwtSettings.AccessTokenLifetime,
            SigningCredentials = new SigningCredentials(jwt.SigningKey, SecurityAlgorithms.HmacSha256),
        });

    private static readonly ServiceError InvalidRefreshToken = ServiceError.Unauthorized("refresh_token_invalid");
}
