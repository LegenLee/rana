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
