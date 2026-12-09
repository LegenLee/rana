namespace Rana.Core.Entities;

// 2026-12-08 역할을 시스템 역할과 프로젝트 역할 두 테이블로 나눔. 한 테이블이면 시스템 배정이 프로젝트 역할을 가리키는 것을 DB가 막지 못함.
/// <summary>
/// 시스템 역할. 프로그램 전체에 걸리는 동작(Permissions.ActionScope.System)의 묶음이다. 관리자만 만들고 고친다.
/// 한 사람이 역할을 여럿 가지면 권한은 합집합이다. 기본 역할은 정확히 하나이고, 새 계정에 배정된다.
/// </summary>
public sealed class SystemRole : ITimestamped, IVersioned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>보이는 이름 (Permissions.RoleName.Clean으로 다듬은 값).</summary>
    public required string Name { get; set; }

    /// <summary>중복 검사용 (Permissions.RoleName.Normalize).</summary>
    public required string NormalizedName { get; set; }

    public string? Description { get; set; }

    /// <summary>허용할 동작의 키 (Permissions.SystemActions). 모르는 키나 다른 스코프의 키는 검사할 때 무시한다.</summary>
    public string[] Actions { get; set; } = [];

    /// <summary>새 계정에 배정하는 역할. 정확히 하나다 (유니크 인덱스). 지울 수 없고, 다른 역할을 기본으로 지정해야 바뀐다.</summary>
    public bool IsDefault { get; set; }

    /// <summary>동시 수정 확인용. 동작을 통째로 바꾸므로, 낡은 화면에서 저장해 회수한 동작이 되살아나지 않게 한다.</summary>
    public int Version { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// 프로젝트 역할. 그 프로젝트 안의 동작(Permissions.ActionScope.Project)의 묶음이다.
/// 프로젝트 관리자와 소유자는 역할과 상관없이 그 프로젝트의 모든 동작을 가진다.
/// </summary>
public sealed class ProjectRole : ITimestamped, IVersioned
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ProjectId { get; set; }

    /// <summary>보이는 이름 (Permissions.RoleName.Clean으로 다듬은 값).</summary>
    public required string Name { get; set; }

    /// <summary>중복 검사용 (Permissions.RoleName.Normalize). 프로젝트 안에서 유일하다.</summary>
    public required string NormalizedName { get; set; }

    public string? Description { get; set; }

    /// <summary>허용할 동작의 키 (Permissions.ProjectActions). 모르는 키나 다른 스코프의 키는 검사할 때 무시한다.</summary>
    public string[] Actions { get; set; } = [];

    /// <summary>동시 수정 확인용 (SystemRole.Version과 같은 까닭).</summary>
    public int Version { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>사용자에게 시스템 역할을 배정한다. 사용자를 삭제해도 남아, 복구하면 돌아온다.</summary>
public sealed class UserRole
{
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
}
