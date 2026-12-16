using Rana.Api.Json;
using Rana.Core.Entities;

namespace Rana.Api.Features.MemberTags;

/// <summary>구성원 태그 만들기. 이름은 1~64자(앞뒤 공백 제외, 그 프로젝트 안에서 중복 불가), 색은 #rrggbb이고 생략하면 없음이다.</summary>
public sealed record CreateMemberTagRequest(string Name, string? Color = null);

/// <summary>구성원 태그 고치기. 보낸 필드만 바꾸고, 색에 null을 보내면 지운다. init 속성으로 두는 까닭은 UpdateUserRequest와 같다.</summary>
public sealed record UpdateMemberTagRequest
{
    public Optional<string?> Name { get; init; }
    public Optional<string?> Color { get; init; }
}

public sealed record MemberTagResponse(Guid Id, string Name, string? Color, DateTime CreatedAt)
{
    public static MemberTagResponse From(ProjectMemberTag tag) => new(tag.Id, tag.Name, tag.Color, tag.CreatedAt);
}

public sealed record MemberTagListResponse(IReadOnlyList<MemberTagResponse> Tags);
