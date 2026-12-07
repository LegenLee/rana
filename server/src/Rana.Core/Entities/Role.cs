namespace Rana.Core.Entities;

public enum RoleScope
{
    System,
    Project,
}

/// <summary>
/// 역할. 할 수 있는 동작의 묶음이다. 동작 목록은 코드에 고정하고, 여기에는 허용할 동작의 키만 적는다.
/// 한 사람이 역할을 여럿 가지면 권한은 합집합이다.
/// </summary>
public sealed class Role : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public RoleScope Scope { get; set; }

    /// <summary>Scope가 Project일 때만.</summary>
    public Guid? ProjectId { get; set; }

    public required string Name { get; set; }
    public string? Description { get; set; }
    public string[] Actions { get; set; } = [];

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>사용자에게 시스템 역할을 배정한다.</summary>
public sealed class UserRole
{
    public Guid UserId { get; set; }
    public Guid RoleId { get; set; }
}
