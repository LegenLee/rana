namespace Rana.Core.Entities;

public sealed class Project : ITimestamped, ISoftDeletable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>작업 번호 앞에 붙는 글자 (예: RANA). 휴지통에 있는 프로젝트의 키와도 겹칠 수 없다.</summary>
    public required string Key { get; set; }

    public required string Name { get; set; }
    public string? Description { get; set; }

    /// <summary>만든 사람. 권한은 프로젝트 관리자와 같다. 관리자는 언제든 바꿀 수 있다.</summary>
    public Guid OwnerId { get; set; }

    /// <summary>마지막으로 매긴 작업 번호. 새 작업은 이 값에 1을 더해 받는다.</summary>
    public int LastTaskNumber { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
}

public sealed class ProjectMember
{
    public Guid ProjectId { get; set; }
    public Guid UserId { get; set; }

    /// <summary>참이면 그 프로젝트 안에서 역할 제한을 받지 않는다. 소유자는 이 값과 상관없이 프로젝트 관리자다.</summary>
    public bool IsProjectAdmin { get; set; }

    public DateTime JoinedAt { get; set; }
}

/// <summary>
/// 프로젝트 일반 사용자에게 프로젝트 역할을 배정한다. 역할은 같은 프로젝트의 것만 가리킬 수 있다 (복합 FK).
/// 구성원에서 빠지면 함께 지워진다.
/// </summary>
public sealed class ProjectMemberRole
{
    public Guid ProjectId { get; set; }
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
}

// 2026-12-15 프로젝트 구성원 태그를 더함.
/// <summary>
/// 프로젝트 구성원 태그. "이 사람은 FE를 맡는다"처럼 구성원을 표시하는 데만 쓰고, 권한과는 관계없다 (권한은 프로젝트 역할이 준다).
/// 프로젝트마다 따로 있는 목록이고, 작업 태그(Tag)와 다른 목록이다.
/// </summary>
public sealed class ProjectMemberTag
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ProjectId { get; set; }

    /// <summary>보이는 이름 (Projects.ProjectText.Clean으로 다듬은 값).</summary>
    public required string Name { get; set; }

    /// <summary>중복 검사용 (Projects.ProjectText.Normalize). 프로젝트 안에서 유일하다.</summary>
    public required string NormalizedName { get; set; }

    /// <summary>#rrggbb (소문자). 없으면 화면이 정한다.</summary>
    public string? Color { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// 구성원에게 붙인 프로젝트 구성원 태그. 태그는 같은 프로젝트의 것만 가리킬 수 있다 (복합 FK).
/// 구성원에서 빠지거나 태그를 지우면 함께 지워진다.
/// </summary>
public sealed class ProjectMemberTagAssignment
{
    public Guid ProjectId { get; set; }
    public Guid UserId { get; set; }
    public Guid TagId { get; set; }
}
