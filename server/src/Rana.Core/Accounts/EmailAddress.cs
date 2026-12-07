using System.Net.Mail;
using System.Text;

namespace Rana.Core.Accounts;

/// <summary>
/// 이메일. 화면에는 입력한 그대로 보여 주고, 중복 검사는 정규화한 값(앞뒤 공백 제거, NFC, 소문자)으로 한다.
/// 대소문자만 다른 주소는 실제로 같은 우편함이기 때문이다.
/// </summary>
public static class EmailAddress
{
    public const int MaxLength = 320;

    public static bool IsValid(string value) =>
        value.Length <= MaxLength
        && MailAddress.TryCreate(value, out var parsed)
        && parsed.Address == value.Trim();

    public static string Normalize(string value) => value.Trim().Normalize(NormalizationForm.FormC).ToLowerInvariant();
}
