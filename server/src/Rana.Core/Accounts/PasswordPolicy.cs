using System.Text;

namespace Rana.Core.Accounts;

public enum PasswordValidation
{
    Valid,
    TooShort,
    TooLong,
}

/// <summary>
/// 비밀번호 정책. NIST SP 800-63B를 따라 길이만 본다. 대문자·특수문자 같은 조합 규칙은
/// 사용자가 예측 가능한 변형을 쓰게 만들 뿐이라 두지 않는다.
/// 길이는 해시할 때와 같은 NFC 정규화 뒤의 글자(코드 포인트) 수로 센다. macOS에서 자모가 풀린 채(NFD) 들어온
/// 한글이나 UTF-16 두 칸을 쓰는 이모지가 실제보다 길게 세어지지 않게 하려는 것이다.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    public static PasswordValidation Validate(string password)
    {
        // 정규화와 글자 세기에 드는 일을 묶어 두려고, 분명히 긴 입력은 먼저 거른다.
        if (password.Length > MaxLength * 8)
        {
            return PasswordValidation.TooLong;
        }

        return password.Normalize(NormalizationForm.FormC).EnumerateRunes().Count() switch
        {
            < MinLength => PasswordValidation.TooShort,
            > MaxLength => PasswordValidation.TooLong,
            _ => PasswordValidation.Valid,
        };
    }

    /// <summary>해시와 같은 기준(NFC)으로 두 비밀번호가 같은지 본다.</summary>
    public static bool AreSame(string a, string b) =>
        string.Equals(a.Normalize(NormalizationForm.FormC), b.Normalize(NormalizationForm.FormC), StringComparison.Ordinal);
}
