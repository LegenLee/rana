using System.Text.RegularExpressions;

namespace Rana.Core.Projects;

// 2026-12-16 MemberTagRules에 있던 색 검사를 꺼냄. 작업 상태와 작업 태그도 같은 규칙을 쓴다.
/// <summary>태그와 상태의 색. #rrggbb이고 소문자로 저장한다. 없어도 된다.</summary>
public static partial class HexColor
{
    [GeneratedRegex(@"^#[0-9A-Fa-f]{6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool IsValid(string color) => Pattern().IsMatch(color);

    /// <summary>저장하는 색. IsValid를 통과한 값에만 쓴다.</summary>
    public static string Normalize(string color) => color.ToLowerInvariant();
}
