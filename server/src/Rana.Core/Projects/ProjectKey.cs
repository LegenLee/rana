using System.Text.RegularExpressions;

namespace Rana.Core.Projects;

public enum ProjectKeyValidation
{
    Valid,
    Empty,

    /// <summary>길이가 맞지 않거나, 문자로 시작하지 않거나, ASCII 문자와 숫자 밖의 글자가 있다.</summary>
    Invalid,
}

/// <summary>
/// 프로젝트 키 규칙. 작업 번호 앞에 붙는다 (RANA-123).
/// <list type="bullet">
/// <item>ASCII 문자로 시작하는 ASCII 문자와 숫자 2~32자. 소문자로 보내도 받고, 대문자로 바꿔 저장한다.</item>
/// <item>휴지통에 있는 프로젝트의 키와도 겹칠 수 없다 (유니크 인덱스).</item>
/// <item>1단계에서는 바꿀 수 없다. 작업 본문에 적힌 작업 번호가 깨지지 않게, 바꾸기는 옛 키를 별칭으로 남기는 일과 함께 나중에 한다.</item>
/// </list>
/// </summary>
public static partial class ProjectKey
{
    public const int MinLength = 2;
    public const int MaxLength = 32;

    /// <summary>
    /// 대문자로 바꾸기 전에 ASCII인지 본다. 바꾼 뒤에 보면 'ı'(점 없는 i)처럼 대문자가 ASCII가 되는 글자가 통과한다.
    /// '$'는 끝의 줄바꿈 앞에서도 맞으므로 '\z'를 쓴다.
    /// </summary>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    /// <summary>앞뒤 공백은 지우고 본다.</summary>
    public static ProjectKeyValidation Validate(string? key) => key?.Trim() switch
    {
        null or "" => ProjectKeyValidation.Empty,
        { Length: < MinLength or > MaxLength } => ProjectKeyValidation.Invalid,
        var trimmed when !Pattern().IsMatch(trimmed) => ProjectKeyValidation.Invalid,
        _ => ProjectKeyValidation.Valid,
    };

    /// <summary>저장하는 키. Validate를 통과한 값에만 쓴다.</summary>
    public static string Normalize(string key) => key.Trim().ToUpperInvariant();
}
