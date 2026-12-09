using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace Rana.Core.Accounts;

public enum UsernameValidation
{
    Valid,
    Empty,
    TooLong,

    /// <summary>허용하지 않는 글자, 숫자나 기호로 시작, 기호로 끝남, 기호 연속.</summary>
    InvalidFormat,

    Reserved,
}

/// <summary>
/// 아이디 규칙.
/// <list type="bullet">
/// <item>ASCII 라틴 문자, 숫자, '_', '-', '.'만 쓴다.</item>
/// <item>문자로 시작하고, 문자나 숫자로 끝난다. 기호는 연달아 쓸 수 없다.</item>
/// <item>최대 128자. 예약어는 쓸 수 없다.</item>
/// <item>비교할 때 대소문자를 구분하지 않는다.</item>
/// </list>
/// 화면에는 입력한 그대로(User.Username) 보여 주고, 중복 검사와 로그인 조회는 Normalize한 값(User.NormalizedUsername)으로 한다.
/// </summary>
public static partial class Username
{
    public const int MaxLength = 128;

    /// <summary>시스템 메시지, 봇, 멘션, API 경로와 헷갈릴 이름. 정규화한 값(소문자)으로 비교한다.</summary>
    public static readonly FrozenSet<string> Reserved = FrozenSet.ToFrozenSet(
    [
        "admin", "administrator", "root", "system", "sys", "rana", "bot", "owner", "moderator",
        "support", "help", "api", "me", "null", "undefined", "anonymous", "unknown", "deleted",
        "everyone", "all", "here", "channel",
    ]);

    /// <summary>
    /// 문자 하나로 시작하고, 그 뒤로 "기호 하나(없어도 됨) + 문자나 숫자"가 되풀이된다.
    /// 그래서 기호로 끝나거나 기호가 연달아 올 수 없다.
    /// [A-Za-z0-9]는 대소문자 무시 옵션 없이 쓰면 ASCII만 받는다. '$'는 끝의 줄바꿈 앞에서도 맞으므로 '\z'를 쓴다.
    /// </summary>
    [GeneratedRegex(@"^[A-Za-z](?:[._-]?[A-Za-z0-9])*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static UsernameValidation Validate(string value)
    {
        if (value.Length == 0)
        {
            return UsernameValidation.Empty;
        }

        if (value.Length > MaxLength)
        {
            return UsernameValidation.TooLong;
        }

        if (!Pattern().IsMatch(value))
        {
            return UsernameValidation.InvalidFormat;
        }

        return Reserved.Contains(Normalize(value)) ? UsernameValidation.Reserved : UsernameValidation.Valid;
    }

    public static bool IsValid(string value) => Validate(value) == UsernameValidation.Valid;

    /// <summary>ASCII만 받으므로 소문자로 바꾸는 것으로 충분하다.</summary>
    public static string Normalize(string value) => value.ToLowerInvariant();
}
