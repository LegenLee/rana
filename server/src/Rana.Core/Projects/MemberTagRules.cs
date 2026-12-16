using System.Text.RegularExpressions;

namespace Rana.Core.Projects;

/// <summary>
/// 프로젝트 구성원 태그의 이름과 색. 이름은 ProjectText로 다듬은 1~64자이고, 소문자로 맞춘 값이 같으면 같은 이름이다 (프로젝트 안에서 중복 불가).
/// 색은 #rrggbb이고 소문자로 저장한다. 없어도 된다.
/// </summary>
public static partial class MemberTagRules
{
    public const int NameMaxLength = 64;

    [GeneratedRegex(@"^#[0-9A-Fa-f]{6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ColorPattern();

    public static bool IsColor(string color) => ColorPattern().IsMatch(color);

    /// <summary>저장하는 색. IsColor를 통과한 값에만 쓴다.</summary>
    public static string NormalizeColor(string color) => color.ToLowerInvariant();
}
