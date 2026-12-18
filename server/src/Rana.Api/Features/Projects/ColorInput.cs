using Rana.Core.Projects;

namespace Rana.Api.Features.Projects;

// 2026-12-16 MemberTagService에 있던 검사를 꺼내고, 오류 코드를 member_tag_color_invalid에서 color_invalid로 바꿈.
/// <summary>상태, 작업 태그, 구성원 태그가 함께 쓰는 색 검사.</summary>
public static class ColorInput
{
    /// <summary>#rrggbb만 받고 소문자로 저장한다. null이면 없음이다.</summary>
    public static ServiceResult<string?> Parse(string? color) => color switch
    {
        null => new ServiceResult<string?>(null, null),
        _ when HexColor.IsValid(color) => HexColor.Normalize(color),
        _ => ServiceError.BadRequest("color_invalid"),
    };
}
