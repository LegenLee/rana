using Microsoft.EntityFrameworkCore;
using Rana.Api.Features.Sessions;
using Rana.Core.Accounts;
using Rana.Core.Entities;
using Rana.Core.Security;
using Rana.Data;

namespace Rana.Api.Features.Auth;

/// <summary>로그인과 비밀번호 변경. HTTP는 모른다.</summary>
public sealed class AuthService(RanaDbContext db, SessionService sessions, TimeProvider time)
{
    public const int MaxFailedAttempts = 5;
    public const int ClientNameMaxLength = 128;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    // 없는 아이디나 잠긴 계정도 해시 한 번만큼 시간을 쓰게 해서, 응답 시간으로 아이디가 있는지 알아낼 수 없게 한다.
    private static readonly string DummyHash = PasswordHasher.Hash("rana-dummy-password-for-timing");

    /// <summary>
    /// 없는 아이디, 틀린 비밀번호, 잠긴 계정은 모두 같은 오류(invalid_credentials)로 답한다.
    /// 잠긴 동안 비밀번호가 맞을 때만 다르게 답하면, 공격자가 잠긴 동안에도 비밀번호를 시험할 수 있게 되기 때문이다.
    /// </summary>
    public async Task<ServiceResult<User>> LoginAsync(string username, string password, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var normalized = Username.Normalize(username);
        var user = await db.Users.SingleOrDefaultAsync(
            u => u.NormalizedUsername == normalized && u.DeletedAt == null && u.Type == UserType.Human,
            cancellationToken);

        if (user?.PasswordHash is null)
        {
            PasswordHasher.Verify(password, DummyHash);
            // 있는 사용자가 틀렸을 때 하는 DB 쓰기만큼 시간을 맞춘다 (아무 행도 바꾸지 않는다).
            await db.Users.Where(u => u.Id == Guid.Empty)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedLoginCount, u => u.FailedLoginCount + 1), cancellationToken);
            return InvalidCredentials;
        }

        if (!await TryReserveAttemptAsync(user.Id, now, cancellationToken))
        {
            PasswordHasher.Verify(password, DummyHash);
            return InvalidCredentials;
        }

        var verification = PasswordHasher.Verify(password, user.PasswordHash);
        if (verification == PasswordVerification.Failed)
        {
            await LockIfExhaustedAsync(user.Id, now, cancellationToken);
            return InvalidCredentials;
        }

        // 비밀번호는 맞았으니 선점한 시도를 돌려준다.
        await ResetAttemptsAsync(user.Id, cancellationToken);
        if (user.PasswordExpiresAt <= now)
        {
            return ServiceError.Unauthorized("one_time_password_expired");
        }

        if (verification == PasswordVerification.SuccessRehashNeeded)
        {
            user.PasswordHash = PasswordHasher.Hash(password);
            await db.SaveChangesAsync(cancellationToken);
        }

        return user;
    }

    /// <summary>
    /// 비밀번호를 바꾸면 securityStamp를 갈아 다른 기기의 세션을 끊고, 세션과 갱신 토큰도 모두 폐기한다.
    /// 웹에서 바꾼 경우에는 keepSessionId로 지금 세션을 남긴다 (새 stamp로 쿠키를 다시 발급한다).
    /// 일회용 비밀번호로 들어온 사용자는 그 일회용 비밀번호를 현재 비밀번호로 낸다.
    /// 현재 비밀번호가 틀린 것도 로그인 실패와 같은 잠금 횟수에 넣는다 (세션을 훔친 사람의 추측을 막으려는 것).
    /// </summary>
    public async Task<ServiceResult<User>> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, Guid? keepSessionId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && u.DeletedAt == null, cancellationToken);
        if (user?.PasswordHash is null)
        {
            return ServiceError.BadRequest("current_password_invalid");
        }

        // 이미 로그인한 사용자라 잠겼다고 알려 줘도 아이디가 드러날 걱정이 없다.
        if (!await TryReserveAttemptAsync(user.Id, now, cancellationToken))
        {
            PasswordHasher.Verify(currentPassword, DummyHash);
            return ServiceError.Locked("account_locked");
        }

        if (PasswordHasher.Verify(currentPassword, user.PasswordHash) == PasswordVerification.Failed)
        {
            await LockIfExhaustedAsync(user.Id, now, cancellationToken);
            return ServiceError.BadRequest("current_password_invalid");
        }

        // 현재 비밀번호는 맞았으니 선점한 시도를 돌려준다.
        await ResetAttemptsAsync(user.Id, cancellationToken);
        if (PasswordPolicy.AreSame(currentPassword, newPassword))
        {
            return ServiceError.BadRequest("password_unchanged");
        }

        if (PasswordProblem(newPassword) is { } problem)
        {
            return problem;
        }

        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.PasswordExpiresAt = null;
        user.MustChangePassword = false;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await db.SaveChangesAsync(cancellationToken);
        await sessions.RevokeAllAsync(user.Id, keepSessionId, cancellationToken);
        return user;
    }

    public static ServiceError? PasswordProblem(string password) => PasswordPolicy.Validate(password) switch
    {
        PasswordValidation.TooShort => ServiceError.BadRequest("password_too_short", new Dictionary<string, object> { ["min"] = PasswordPolicy.MinLength }),
        PasswordValidation.TooLong => ServiceError.BadRequest("password_too_long", new Dictionary<string, object> { ["max"] = PasswordPolicy.MaxLength }),
        _ => null,
    };

    public static ServiceError? ClientNameProblem(string? clientName) => clientName is { Length: > ClientNameMaxLength }
        ? ServiceError.BadRequest("client_name_too_long", new Dictionary<string, object> { ["max"] = ClientNameMaxLength })
        : null;

    /// <summary>
    /// 비밀번호를 검증하기 전에 시도 한 번을 DB에서 원자적으로 선점한다. 잠기지 않았고 시도 횟수가 한도 미만일 때만 된다.
    /// 검증(PBKDF2)이 끝난 뒤에 실패를 기록하면, 다섯 번째 실패가 저장되기 전에 들어온 요청이 모두 검증까지 가서
    /// 병렬 요청으로 수백 개의 비밀번호를 시험할 수 있다. 선점하면 한 번에 검증되는 것은 최대 MaxFailedAttempts개다.
    /// </summary>
    private async Task<bool> TryReserveAttemptAsync(Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        var reserved = await db.Users
            .Where(u => u.Id == userId && (u.LockoutEnd == null || u.LockoutEnd <= now) && u.FailedLoginCount < MaxFailedAttempts)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedLoginCount, u => u.FailedLoginCount + 1), cancellationToken);
        if (reserved == 1)
        {
            return true;
        }

        // 한도만큼 시도했는데 잠금이 걸리지 않은 상태(검증 도중 요청이 끊긴 경우 등)는 여기서 잠금으로 바꾼다.
        // 그대로 두면 횟수가 내려가지 않아 그 계정은 영영 로그인할 수 없다.
        await LockIfExhaustedAsync(userId, now, cancellationToken);
        return false;
    }

    /// <summary>선점한 시도가 한도에 닿았으면 잠그고 횟수를 0으로 돌린다.</summary>
    private async Task LockIfExhaustedAsync(Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        DateTime? lockoutEnd = now + LockoutDuration;
        await db.Users
            .Where(u => u.Id == userId && u.FailedLoginCount >= MaxFailedAttempts && (u.LockoutEnd == null || u.LockoutEnd <= now))
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.LockoutEnd, lockoutEnd)
                .SetProperty(u => u.FailedLoginCount, 0), cancellationToken);
    }

    /// <summary>
    /// 비밀번호가 맞았을 때 선점한 시도를 돌려준다. 추적 중인 엔티티로 0을 쓰면 처음 읽은 값도 0일 때 변경으로 보지 않아
    /// 선점한 횟수가 남으므로, DB에 직접 쓴다.
    /// </summary>
    private async Task ResetAttemptsAsync(Guid userId, CancellationToken cancellationToken)
    {
        DateTime? noLockout = null;
        await db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.FailedLoginCount, 0)
                .SetProperty(u => u.LockoutEnd, noLockout), cancellationToken);
    }

    private static readonly ServiceError InvalidCredentials = ServiceError.Unauthorized("invalid_credentials");
}
