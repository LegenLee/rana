using System.Collections.Frozen;

namespace Rana.Api.Features.Audit;

// 2026-12-08 보관 기간을 영역이 아니라 양으로 가르고, 도난 판정, 잠김, 비밀번호 변경 실패를 1년 갈래에 둠.
/// <summary>
/// 보관 기간의 갈래. 영역이 아니라 양으로 가른다: 양이 많은 것(로그인 성공과 실패, 집계, 다른 기기 끊기)은 짧게(90일),
/// 그 밖은 길게(1년) 둔다. 도난 판정, 잠김, 비밀번호 변경 실패는 드물고 사건 대응에 값진 기록이라 길게 둔다.
/// </summary>
public enum AuditRetentionClass
{
    Short,
    Long,
}

/// <summary>
/// 감사 사건 키. 코드에 고정하고, 한 번 정한 키의 뜻은 바꾸지 않는다 (바꿔야 하면 새 키를 만든다).
/// 화면 이름은 locales의 audit.{키}에 있다.
/// </summary>
public static class AuditEvents
{
    public const string UserCreate = "user.create";
    public const string UserUpdate = "user.update";
    public const string UserPromote = "user.promote";
    public const string UserDemote = "user.demote";
    public const string UserDelete = "user.delete";
    public const string UserRestore = "user.restore";
    public const string UserOneTimePasswordIssue = "user.otp_issue";
    public const string UserUnlock = "user.unlock";
    public const string UserPasswordChange = "user.password_change";

    public const string LoginSucceeded = "auth.login_succeeded";
    public const string LoginFailed = "auth.login_failed";

    /// <summary>집계: 잠긴 계정에 대한 시도 (대상 계정이 키에 들어감)</summary>
    public const string LoginWhileLocked = "auth.login_while_locked";

    /// <summary>집계: 없는 아이디로 한 시도 (입력값은 남기지 않음)</summary>
    public const string LoginUnknownUser = "auth.login_unknown_user";

    public const string Lockout = "auth.lockout";
    public const string PasswordChangeFailed = "auth.password_change_failed";
    public const string RefreshTokenReuse = "auth.refresh_reuse";

    public const string SessionRevoke = "session.revoke";

    public const string AuditPurged = "audit.purged";

    public static readonly FrozenDictionary<string, AuditRetentionClass> All = new Dictionary<string, AuditRetentionClass>
    {
        [UserCreate] = AuditRetentionClass.Long,
        [UserUpdate] = AuditRetentionClass.Long,
        [UserPromote] = AuditRetentionClass.Long,
        [UserDemote] = AuditRetentionClass.Long,
        [UserDelete] = AuditRetentionClass.Long,
        [UserRestore] = AuditRetentionClass.Long,
        [UserOneTimePasswordIssue] = AuditRetentionClass.Long,
        [UserUnlock] = AuditRetentionClass.Long,
        [UserPasswordChange] = AuditRetentionClass.Long,
        [LoginSucceeded] = AuditRetentionClass.Short,
        [LoginFailed] = AuditRetentionClass.Short,
        [LoginWhileLocked] = AuditRetentionClass.Short,
        [LoginUnknownUser] = AuditRetentionClass.Short,
        [Lockout] = AuditRetentionClass.Long,
        [PasswordChangeFailed] = AuditRetentionClass.Long,
        [RefreshTokenReuse] = AuditRetentionClass.Long,
        [SessionRevoke] = AuditRetentionClass.Short,
        [AuditPurged] = AuditRetentionClass.Long,
    }.ToFrozenDictionary();
}

/// <summary>대상의 종류. 여러 테이블을 가리키므로 감사 기록에는 FK 없이 종류와 id만 남긴다.</summary>
public static class AuditTargets
{
    public const string User = "user";
    public const string Session = "session";
    public const string AuditLog = "audit_log";
}
