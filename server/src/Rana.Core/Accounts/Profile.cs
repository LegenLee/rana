using System.Text.RegularExpressions;

namespace Rana.Core.Accounts;

/// <summary>프로필 값의 규칙. 길이는 DB 칼럼 길이와 같다.</summary>
public static partial class Profile
{
    public const int NameMaxLength = 256;
    public const int LocaleMaxLength = 35;
    public const int TimeZoneMaxLength = 64;

    /// <summary>BCP 47 언어 태그의 모양만 본다 (예: ko, ko-KR, zh-Hant-TW). 운영체제의 문화권 데이터에 기대지 않는다.</summary>
    [GeneratedRegex(@"^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*\z", RegexOptions.CultureInvariant)]
    private static partial Regex LocalePattern();

    public static bool IsValidLocale(string locale) =>
        locale.Length <= LocaleMaxLength && LocalePattern().IsMatch(locale);

    /// <summary>
    /// IANA 시간대 이름 (예: Asia/Seoul)만 받는다. 리눅스에서도 "Korea Standard Time" 같은 Windows 이름이 찾아지지만,
    /// 브라우저(Intl.DateTimeFormat)나 다른 언어의 백엔드는 IANA 이름만 알아듣는다.
    /// </summary>
    public static bool IsValidTimeZone(string timeZone) =>
        timeZone.Length is > 0 and <= TimeZoneMaxLength
        && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var found)
        && found.HasIanaId;
}
