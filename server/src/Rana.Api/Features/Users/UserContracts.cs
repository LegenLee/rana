using Rana.Core.Entities;

namespace Rana.Api.Features.Users;

/// <summary>
/// 다른 사람에게 보이는 사용자. 이메일과 계정 상태는 싣지 않는다.
/// IsDeleted는 삭제된 사용자가 남아 있는 곳(구성원 목록 등)에서 표시하려는 것이다.
/// </summary>
public sealed record UserSummary(Guid Id, string Username, string? Name, bool IsDeleted)
{
    public static UserSummary From(User user) => new(user.Id, user.Username, user.Name, user.DeletedAt is not null);
}

public sealed record UserSearchResponse(IReadOnlyList<UserSummary> Users);
