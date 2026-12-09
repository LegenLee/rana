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

// 2026-12-09 사건 키와 이름을 과거형으로 바꿈. 같은 꼴(영역.동사)인 권한 동작의 키와 헷갈리지 않게 함.
/// <summary>
/// 감사 사건 키. 일어난 일을 과거형으로 적는다 (user.created, role.assigned). 할 수 있는 일인 권한 동작(Permissions.ActionCatalog)과 다르다.
/// 코드에 고정하고, 한 번 정한 키의 뜻은 바꾸지 않는다 (바꿔야 하면 새 키를 만든다). 화면 이름은 locales의 audit.{키}에 있다.
/// </summary>
public static class AuditEvents
{
    public const string UserCreated = "user.created";
    public const string UserUpdated = "user.updated";
    public const string UserPromoted = "user.promoted";
    public const string UserDemoted = "user.demoted";
    public const string UserDeleted = "user.deleted";
    public const string UserRestored = "user.restored";
    public const string UserOneTimePasswordIssued = "user.otp_issued";
    public const string UserUnlocked = "user.unlocked";
    public const string UserPasswordChanged = "user.password_changed";

    public const string LoginSucceeded = "auth.login_succeeded";
    public const string LoginFailed = "auth.login_failed";

    /// <summary>집계: 잠긴 계정에 대한 시도 (대상 계정이 키에 들어감)</summary>
    public const string LoginFailedWhileLocked = "auth.login_failed_while_locked";

    /// <summary>집계: 없는 아이디로 한 시도 (입력값은 남기지 않음)</summary>
    public const string LoginFailedUnknownUser = "auth.login_failed_unknown_user";

    public const string LockedOut = "auth.locked_out";
    public const string PasswordChangeFailed = "auth.password_change_failed";
    public const string RefreshTokenReused = "auth.refresh_token_reused";

    public const string SessionRevoked = "session.revoked";

    public const string RoleCreated = "role.created";

    /// <summary>바뀐 필드마다 전과 후를 남긴다 (이름, 설명, 동작).</summary>
    public const string RoleUpdated = "role.updated";

    /// <summary>잃는 사람마다 role.unassigned(cause role_deleted)가 함께 남는다.</summary>
    public const string RoleDeleted = "role.deleted";

    public const string RoleMadeDefault = "role.made_default";

    /// <summary>대상은 사용자다. 계정을 만들거나 복구하며 생기는 배정도 남긴다 (cause created, restored).</summary>
    public const string RoleAssigned = "role.assigned";

    /// <summary>대상은 사용자다. 계정 삭제와 역할 삭제로 잃는 것도 남긴다 (cause deleted, role_deleted).</summary>
    public const string RoleUnassigned = "role.unassigned";

    public const string AuditPurged = "audit.purged";

    public static readonly FrozenDictionary<string, AuditRetentionClass> All = new Dictionary<string, AuditRetentionClass>
    {
        [UserCreated] = AuditRetentionClass.Long,
        [UserUpdated] = AuditRetentionClass.Long,
        [UserPromoted] = AuditRetentionClass.Long,
        [UserDemoted] = AuditRetentionClass.Long,
        [UserDeleted] = AuditRetentionClass.Long,
        [UserRestored] = AuditRetentionClass.Long,
        [UserOneTimePasswordIssued] = AuditRetentionClass.Long,
        [UserUnlocked] = AuditRetentionClass.Long,
        [UserPasswordChanged] = AuditRetentionClass.Long,
        [LoginSucceeded] = AuditRetentionClass.Short,
        [LoginFailed] = AuditRetentionClass.Short,
        [LoginFailedWhileLocked] = AuditRetentionClass.Short,
        [LoginFailedUnknownUser] = AuditRetentionClass.Short,
        [LockedOut] = AuditRetentionClass.Long,
        [PasswordChangeFailed] = AuditRetentionClass.Long,
        [RefreshTokenReused] = AuditRetentionClass.Long,
        [SessionRevoked] = AuditRetentionClass.Short,
        [RoleCreated] = AuditRetentionClass.Long,
        [RoleUpdated] = AuditRetentionClass.Long,
        [RoleDeleted] = AuditRetentionClass.Long,
        [RoleMadeDefault] = AuditRetentionClass.Long,
        [RoleAssigned] = AuditRetentionClass.Long,
        [RoleUnassigned] = AuditRetentionClass.Long,
        [AuditPurged] = AuditRetentionClass.Long,
    }.ToFrozenDictionary();
}

/// <summary>대상의 종류. 여러 테이블을 가리키므로 감사 기록에는 FK 없이 종류와 id만 남긴다.</summary>
public static class AuditTargets
{
    public const string User = "user";
    public const string Session = "session";
    public const string Role = "role";
    public const string AuditLog = "audit_log";
}
