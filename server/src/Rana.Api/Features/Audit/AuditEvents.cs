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
/// 프로젝트 영역(project, project_role, member_tag, status, tag, task)의 사건은 모두 감사 기록의 ProjectId를 채우고, 그때의 프로젝트 키를 details에 남긴다.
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

    // 2026-12-15 프로젝트 설정의 사건을 더함 (기획 문서 2026-12-09 기준: 프로젝트 설정은 감사 기록, 작업 내용은 작업 이력).

    /// <summary>함께 넣은 기본 역할과 상태의 이름을 남긴다.</summary>
    public const string ProjectCreated = "project.created";

    /// <summary>바뀐 필드마다 전과 후를 남긴다 (이름, 설명).</summary>
    public const string ProjectUpdated = "project.updated";

    /// <summary>휴지통으로 옮김.</summary>
    public const string ProjectDeleted = "project.deleted";

    public const string ProjectRestored = "project.restored";

    /// <summary>영구 삭제. 사람이 했으면 cause purged, 보관 기간이 지나 정리 작업이 했으면 retention이다.</summary>
    public const string ProjectPurged = "project.purged";

    public const string ProjectOwnerChanged = "project.owner_changed";

    /// <summary>대상은 사용자다. 함께 받은 역할과 프로젝트 관리자는 project_role.assigned와 project.admin_appointed(cause added)로 따로 남는다.</summary>
    public const string ProjectMemberAdded = "project.member_added";

    /// <summary>
    /// 대상은 사용자다 (cause removed, left). 붙어 있던 구성원 태그는 그 수만 남긴다.
    /// 잃는 역할과 프로젝트 관리자는 project_role.unassigned와 project.admin_dismissed(같은 cause)로 따로 남는다.
    /// </summary>
    public const string ProjectMemberRemoved = "project.member_removed";

    /// <summary>대상은 사용자다. cause는 appointed, added(넣을 때), owner_changed(소유권을 넘긴 전 소유자)다.</summary>
    public const string ProjectAdminAppointed = "project.admin_appointed";

    /// <summary>대상은 사용자다. cause는 dismissed, removed, left다.</summary>
    public const string ProjectAdminDismissed = "project.admin_dismissed";

    public const string ProjectRoleCreated = "project_role.created";

    /// <summary>바뀐 필드마다 전과 후를 남긴다 (이름, 설명, 동작).</summary>
    public const string ProjectRoleUpdated = "project_role.updated";

    /// <summary>잃는 사람마다 project_role.unassigned(cause role_deleted)가 함께 남는다.</summary>
    public const string ProjectRoleDeleted = "project_role.deleted";

    /// <summary>대상은 사용자다. cause는 assigned, added(구성원을 넣을 때)다.</summary>
    public const string ProjectRoleAssigned = "project_role.assigned";

    /// <summary>대상은 사용자다. cause는 unassigned, removed와 left(구성원이 빠질 때), role_deleted(역할 삭제)다.</summary>
    public const string ProjectRoleUnassigned = "project_role.unassigned";

    public const string MemberTagCreated = "member_tag.created";

    /// <summary>바뀐 필드마다 전과 후를 남긴다 (이름, 색).</summary>
    public const string MemberTagUpdated = "member_tag.updated";

    /// <summary>표시용이라 떼어지는 사람마다 남기지 않고 그 수만 남긴다.</summary>
    public const string MemberTagDeleted = "member_tag.deleted";

    /// <summary>대상은 사용자다.</summary>
    public const string MemberTagAssigned = "member_tag.assigned";

    /// <summary>대상은 사용자다.</summary>
    public const string MemberTagUnassigned = "member_tag.unassigned";

    // 2026-12-16 작업 단계의 사건을 더함. 작업 내용의 변경은 작업 이력(TaskHistory)에 남기고, 여기에는 설정의 변경과 영구 삭제만 남긴다.

    public const string StatusCreated = "status.created";

    /// <summary>바뀐 필드마다 전과 후를 남긴다 (이름, 색, 분류, 열의 자리).</summary>
    public const string StatusUpdated = "status.updated";

    /// <summary>있던 작업을 어디로 몇 개 옮겼는지, 또는 휴지통으로 몇 개 보냈는지 남긴다. 작업마다의 변경은 작업 이력에 남는다.</summary>
    public const string StatusDeleted = "status.deleted";

    public const string TagCreated = "tag.created";

    /// <summary>바뀐 필드마다 전과 후를 남긴다 (이름, 색).</summary>
    public const string TagUpdated = "tag.updated";

    /// <summary>붙어 있던 작업의 수만 남긴다.</summary>
    public const string TagDeleted = "tag.deleted";

    /// <summary>
    /// 작업의 영구 삭제. 작업 이력도 함께 지워지므로 여기에 작업 번호와 제목을 남긴다. 사람이 했으면 cause purged,
    /// 보관 기간이 지나 정리 작업이 했으면 retention이다. 프로젝트를 영구 삭제할 때는 남기지 않는다 (project.purged 하나로 안다).
    /// </summary>
    public const string TaskPurged = "task.purged";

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
        [ProjectCreated] = AuditRetentionClass.Long,
        [ProjectUpdated] = AuditRetentionClass.Long,
        [ProjectDeleted] = AuditRetentionClass.Long,
        [ProjectRestored] = AuditRetentionClass.Long,
        [ProjectPurged] = AuditRetentionClass.Long,
        [ProjectOwnerChanged] = AuditRetentionClass.Long,
        [ProjectMemberAdded] = AuditRetentionClass.Long,
        [ProjectMemberRemoved] = AuditRetentionClass.Long,
        [ProjectAdminAppointed] = AuditRetentionClass.Long,
        [ProjectAdminDismissed] = AuditRetentionClass.Long,
        [ProjectRoleCreated] = AuditRetentionClass.Long,
        [ProjectRoleUpdated] = AuditRetentionClass.Long,
        [ProjectRoleDeleted] = AuditRetentionClass.Long,
        [ProjectRoleAssigned] = AuditRetentionClass.Long,
        [ProjectRoleUnassigned] = AuditRetentionClass.Long,
        [MemberTagCreated] = AuditRetentionClass.Long,
        [MemberTagUpdated] = AuditRetentionClass.Long,
        [MemberTagDeleted] = AuditRetentionClass.Long,
        [MemberTagAssigned] = AuditRetentionClass.Long,
        [MemberTagUnassigned] = AuditRetentionClass.Long,
        [StatusCreated] = AuditRetentionClass.Long,
        [StatusUpdated] = AuditRetentionClass.Long,
        [StatusDeleted] = AuditRetentionClass.Long,
        [TagCreated] = AuditRetentionClass.Long,
        [TagUpdated] = AuditRetentionClass.Long,
        [TagDeleted] = AuditRetentionClass.Long,
        [TaskPurged] = AuditRetentionClass.Long,
    }.ToFrozenDictionary();
}

/// <summary>대상의 종류. 여러 테이블을 가리키므로 감사 기록에는 FK 없이 종류와 id만 남긴다.</summary>
public static class AuditTargets
{
    public const string User = "user";
    public const string Session = "session";
    public const string Role = "role";
    public const string AuditLog = "audit_log";
    public const string Project = "project";
    public const string ProjectRole = "project_role";
    public const string MemberTag = "member_tag";
    public const string Status = "status";
    public const string Tag = "tag";
    public const string Task = "task";
}
