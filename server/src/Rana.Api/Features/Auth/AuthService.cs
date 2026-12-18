using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Sessions;
using Rana.Core.Accounts;
using Rana.Core.Entities;
using Rana.Core.Security;
using Rana.Data;

namespace Rana.Api.Features.Auth;

public sealed record SignInCommand(string Username, string Password, ClientKind Client, string? ClientName, string? UserAgent);

/// <summary>로그인한 결과. Tokens는 데스크톱과 앱일 때만 있다 (웹은 쿠키를 쓴다).</summary>
public sealed record SignedIn(User User, UserSession Session, TokenPair? Tokens);

/// <summary>로그인과 비밀번호 변경. HTTP는 모른다.</summary>
public sealed class AuthService(RanaDbContext db, SessionService sessions, TokenService tokens, AuditWriter audit, PasswordHashGate hashGate, TimeProvider time)
{
    public const int MaxFailedAttempts = 5;
    public const int ClientNameMaxLength = 128;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    /// <summary>없는 아이디나 잠긴 계정도 해시 한 번만큼 시간을 쓰게 해서, 응답 시간으로 아이디가 있는지 알아낼 수 없게 한다.</summary>
    private static readonly string DummyHash = PasswordHasher.Hash("rana-dummy-password-for-timing");

    private enum LockCause
    {
        Login,
        PasswordChange,
    }

    // 2026-12-08 하나씩 남기는 실패 기록의 행위자를 그 브라우저에 로그인한 사람으로 정함.
    /// <summary>
    /// 로그인하고 세션을 만든다. 없는 아이디, 틀린 비밀번호, 잠긴 계정은 모두 같은 오류(invalid_credentials)로 답한다.
    /// 잠긴 동안 비밀번호가 맞을 때만 다르게 답하면, 공격자가 잠긴 동안에도 비밀번호를 시험할 수 있게 되기 때문이다.
    /// <list type="bullet">
    /// <item>해시 자리를 먼저 얻고 시도를 선점한다 (PasswordHashGate 참고). 자리가 없으면 아무것도 바꾸지 않고 429다.</item>
    /// <item>검증까지 간 실패는 하나씩, 잠긴 계정과 없는 아이디에 대한 시도는 (1시간, IP)별 집계로 기록한다.
    /// 하나씩 남기는 기록의 행위자는 요청을 보낸 브라우저에 로그인한 사람이다 ("A가 로그인한 채로 B의 비밀번호를 시험함"도 남게).
    /// 여러 사람의 시도를 모으는 집계 행은 익명이다.</item>
    /// <item>성공하면 세션, 로그인 기록, 데스크톱과 앱의 갱신 토큰, 필요하면 다시 만든 해시를 SaveChanges 한 번으로 함께 저장한다.</item>
    /// </list>
    /// </summary>
    public async Task<ServiceResult<SignedIn>> SignInAsync(SignInCommand command, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var normalized = Username.Normalize(command.Username);
        var user = await db.Users.SingleOrDefaultAsync(
            u => u.NormalizedUsername == normalized && u.DeletedAt == null && u.Type == UserType.Human,
            cancellationToken);

        // 자리는 마지막 해시가 끝나면 바로 놓는다. 기록 쓰기처럼 CPU를 쓰지 않는 일까지 쥐고 있으면,
        // 공격 중에 DB 쓰기를 기다리는 요청이 자리를 막아 정상 사용자가 429를 받는다. (Dispose는 두 번 불러도 된다.)
        var slot = await hashGate.EnterAsync(cancellationToken);
        if (slot is null)
        {
            return TooBusy;
        }

        PasswordVerification verification;
        try
        {
            if (user?.PasswordHash is null)
            {
                PasswordHasher.Verify(command.Password, DummyHash);
                slot.Dispose();
                // 입력한 아이디는 남기지 않는다. 아이디 칸에 비밀번호를 잘못 넣으면 평문으로 쌓이기 때문이다.
                await audit.CountAsync(AuditEvents.LoginFailedUnknownUser);
                return InvalidCredentials;
            }

            if (!await TryReserveAttemptAsync(user.Id, now, LockCause.Login))
            {
                PasswordHasher.Verify(command.Password, DummyHash);
                slot.Dispose();
                await audit.CountAsync(AuditEvents.LoginFailedWhileLocked, AuditTargets.User, user.Id);
                return InvalidCredentials;
            }

            verification = PasswordHasher.Verify(command.Password, user.PasswordHash);
            if (verification == PasswordVerification.SuccessRehashNeeded)
            {
                user.PasswordHash = PasswordHasher.Hash(command.Password);
            }
        }
        finally
        {
            slot.Dispose();
        }

        if (verification == PasswordVerification.Failed)
        {
            await RecordFailureAsync(user.Id, now, AuditEvents.LoginFailed, LockCause.Login);
            return InvalidCredentials;
        }

        // 비밀번호는 맞았으니 선점한 시도를 돌려준다.
        await ResetAttemptsAsync(user.Id);
        if (user.PasswordExpiresAt <= now)
        {
            await audit.WriteAsync(new AuditEntry(AuditEvents.LoginFailed, AuditTargets.User, user.Id, new { reason = "one_time_password_expired" }), CancellationToken.None);
            return ServiceError.Unauthorized("one_time_password_expired");
        }

        var session = sessions.Add(user, command.Client, command.ClientName, command.UserAgent);
        var issued = command.Client == ClientKind.Web ? null : tokens.Add(user, session);
        audit.Add(new AuditEntry(
            AuditEvents.LoginSucceeded,
            AuditTargets.User,
            user.Id,
            new { clientName = command.ClientName },
            Actor: AuditActor.Person(user.Id),
            SessionId: session.Id,
            Via: command.Client switch
            {
                ClientKind.Web => AuditVia.Web,
                ClientKind.Desktop => AuditVia.Desktop,
                _ => AuditVia.App,
            }));
        await db.SaveChangesAsync(cancellationToken);
        return new SignedIn(user, session, issued);
    }

    /// <summary>
    /// 비밀번호를 바꾸면 securityStamp를 갈아 다른 기기의 세션을 끊고, 세션과 갱신 토큰도 모두 폐기한다.
    /// 웹에서 바꾼 경우에는 keepSessionId로 지금 세션을 남긴다 (새 stamp로 쿠키를 다시 발급한다).
    /// 일회용 비밀번호로 들어온 사용자는 그 일회용 비밀번호를 현재 비밀번호로 낸다.
    /// 현재 비밀번호가 틀린 것도 로그인 실패와 같은 잠금 횟수에 넣고 기록한다 (세션을 훔친 사람의 추측을 막고 알아보려는 것).
    /// 비밀번호 저장, 세션 폐기, 감사 기록은 한 트랜잭션이다.
    /// </summary>
    public async Task<ServiceResult<User>> ChangePasswordAsync(Guid userId, string currentPassword, string newPassword, Guid? keepSessionId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && u.DeletedAt == null, cancellationToken);
        if (user?.PasswordHash is null)
        {
            return ServiceError.BadRequest("current_password_invalid");
        }

        // 자리는 마지막 해시(새 비밀번호의 해시)가 끝나면 바로 놓는다 (SignInAsync 참고).
        var slot = await hashGate.EnterAsync(cancellationToken);
        if (slot is null)
        {
            return TooBusy;
        }

        ServiceError? problem;
        string? newHash;
        try
        {
            // 이미 로그인한 사용자라 잠겼다고 알려 줘도 아이디가 드러날 걱정이 없다.
            if (!await TryReserveAttemptAsync(user.Id, now, LockCause.PasswordChange))
            {
                PasswordHasher.Verify(currentPassword, DummyHash);
                return ServiceError.Locked("account_locked");
            }

            if (PasswordHasher.Verify(currentPassword, user.PasswordHash) == PasswordVerification.Failed)
            {
                slot.Dispose();
                await RecordFailureAsync(user.Id, now, AuditEvents.PasswordChangeFailed, LockCause.PasswordChange);
                return ServiceError.BadRequest("current_password_invalid");
            }

            problem = PasswordPolicy.AreSame(currentPassword, newPassword)
                ? ServiceError.BadRequest("password_unchanged")
                : PasswordProblem(newPassword);
            newHash = problem is null ? PasswordHasher.Hash(newPassword) : null;
        }
        finally
        {
            slot.Dispose();
        }

        // 현재 비밀번호는 맞았으니 선점한 시도를 돌려준다.
        await ResetAttemptsAsync(user.Id);
        if (problem is not null)
        {
            return problem;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var ended = await sessions.RevokeAllAsync(user.Id, keepSessionId, cancellationToken);
        user.PasswordHash = newHash!;
        user.PasswordExpiresAt = null;
        user.MustChangePassword = false;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Add(new AuditEntry(AuditEvents.UserPasswordChanged, AuditTargets.User, user.Id, new { endedSessions = ended }));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return user;
    }

    public static ServiceError? PasswordProblem(string password) => PasswordPolicy.Validate(password) switch
    {
        PasswordValidation.TooShort => ServiceError.BadRequest("password_too_short", new Dictionary<string, object> { ["min"] = PasswordPolicy.MinLength }),
        PasswordValidation.TooLong => ServiceError.BadRequest("password_too_long", new Dictionary<string, object> { ["max"] = PasswordPolicy.MaxLength }),
        _ => null,
    };

    // 2026-12-16 NUL도 여기서 거절함.
    /// <summary>
    /// 비밀번호를 보기 전에 검사한다. NUL을 저장할 때까지 두면(NulCharacterInterceptor) 맞는 비밀번호에만 400이 나고 기록은 남지 않아,
    /// 흔적 없이 비밀번호를 확인하는 길이 된다.
    /// </summary>
    public static ServiceError? ClientNameProblem(string? clientName) => clientName switch
    {
        { Length: > ClientNameMaxLength } => ServiceError.BadRequest("client_name_too_long", new Dictionary<string, object> { ["max"] = ClientNameMaxLength }),
        not null when clientName.Contains('\0') => ServiceError.BadRequest("invalid_request"),
        _ => null,
    };

    /// <summary>
    /// 비밀번호를 검증하기 전에 시도 한 번을 DB에서 원자적으로 선점한다. 잠기지 않았고 시도 횟수가 한도 미만일 때만 된다.
    /// 검증(PBKDF2)이 끝난 뒤에 실패를 기록하면, 다섯 번째 실패가 저장되기 전에 들어온 요청이 모두 검증까지 가서
    /// 병렬 요청으로 수백 개의 비밀번호를 시험할 수 있다. 선점하면 한 번에 검증되는 것은 최대 MaxFailedAttempts개다.
    /// 선점은 문장 하나라 요청이 끊겨도 반쯤 되지 않는다.
    /// </summary>
    private async Task<bool> TryReserveAttemptAsync(Guid userId, DateTime now, LockCause cause)
    {
        var reserved = await db.Users
            .Where(u => u.Id == userId && (u.LockoutEnd == null || u.LockoutEnd <= now) && u.FailedLoginCount < MaxFailedAttempts)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedLoginCount, u => u.FailedLoginCount + 1), CancellationToken.None);
        if (reserved == 1)
        {
            return true;
        }

        // 한도만큼 시도했는데 잠금이 걸리지 않은 상태(검증 도중 요청이 끊긴 경우 등)는 여기서 잠금으로 바꾼다.
        // 그대로 두면 횟수가 내려가지 않아 그 계정은 영영 로그인할 수 없다. 이때도 잠김을 기록한다.
        await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
        if (await LockIfExhaustedAsync(userId, now))
        {
            await audit.WriteAsync(LockoutEntry(userId, cause), CancellationToken.None);
        }

        await transaction.CommitAsync(CancellationToken.None);
        return false;
    }

    /// <summary>
    /// 검증까지 간 실패를 기록하고, 한도에 닿았으면 잠근다. 잠금과 기록은 한 트랜잭션이고,
    /// 요청이 끊겨도 남게 취소를 받지 않는다 (무작위 대입 공격자는 요청을 보내자마자 끊을 수 있다).
    /// </summary>
    private async Task RecordFailureAsync(Guid userId, DateTime now, string failureEvent, LockCause cause)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(CancellationToken.None);
        var locked = await LockIfExhaustedAsync(userId, now);
        audit.Add(new AuditEntry(failureEvent, AuditTargets.User, userId));
        if (locked)
        {
            audit.Add(LockoutEntry(userId, cause));
        }

        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
    }

    private static AuditEntry LockoutEntry(Guid userId, LockCause cause) => new(
        AuditEvents.LockedOut,
        AuditTargets.User,
        userId,
        new { cause = cause == LockCause.Login ? "login" : "password_change" });

    /// <summary>선점한 시도가 한도에 닿았으면 잠그고 횟수를 0으로 돌린다. 잠갔으면 true.</summary>
    private async Task<bool> LockIfExhaustedAsync(Guid userId, DateTime now)
    {
        DateTime? lockoutEnd = now + LockoutDuration;
        var locked = await db.Users
            .Where(u => u.Id == userId && u.FailedLoginCount >= MaxFailedAttempts && (u.LockoutEnd == null || u.LockoutEnd <= now))
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.LockoutEnd, lockoutEnd)
                .SetProperty(u => u.FailedLoginCount, 0), CancellationToken.None);
        return locked > 0;
    }

    /// <summary>
    /// 비밀번호가 맞았을 때 선점한 시도를 돌려준다. 추적 중인 엔티티로 0을 쓰면 처음 읽은 값도 0일 때 변경으로 보지 않아
    /// 선점한 횟수가 남으므로, DB에 직접 쓴다. 선점처럼 취소를 받지 않는다: 맞는 비밀번호 직후에 요청이 끊긴 일이 쌓여
    /// 공격이 아닌데 계정이 잠기지 않게.
    /// </summary>
    private async Task ResetAttemptsAsync(Guid userId)
    {
        DateTime? noLockout = null;
        await db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.FailedLoginCount, 0)
                .SetProperty(u => u.LockoutEnd, noLockout), CancellationToken.None);
    }

    private static readonly ServiceError InvalidCredentials = ServiceError.Unauthorized("invalid_credentials");

    /// <summary>해시 자리를 기다리는 요청이 너무 많다. 시도를 선점하기 전이라 잠금 횟수는 바뀌지 않았다.</summary>
    public static readonly ServiceError TooBusy = ServiceError.TooManyRequests("too_many_requests");
}
