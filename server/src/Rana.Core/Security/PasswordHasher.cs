using System.Security.Cryptography;
using System.Text;

namespace Rana.Core.Security;

public enum PasswordVerification
{
    Failed,
    Success,

    /// <summary>맞았지만 지금 기준보다 약한 매개변수로 만든 해시다. 새로 해시해서 저장한다.</summary>
    SuccessRehashNeeded,
}

/// <summary>
/// 비밀번호 해시. 특정 프레임워크에 묶이지 않도록 표준 PBKDF2-HMAC-SHA512를 쓰고,
/// 결과는 PHC 형식 문자열로 남긴다: <c>$pbkdf2-sha512$i=210000$&lt;salt&gt;$&lt;hash&gt;</c>
/// (salt와 hash는 패딩 없는 base64). 어느 언어에서든 표준 라이브러리로 검증할 수 있다.
/// </summary>
public static class PasswordHasher
{
    /// <summary>OWASP 권고 (PBKDF2-HMAC-SHA512).</summary>
    public const int Iterations = 210_000;

    private const string AlgorithmId = "pbkdf2-sha512";
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int MaxIterations = 10_000_000;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Derive(password, salt, Iterations, HashSize);
        return $"${AlgorithmId}$i={Iterations}${ToB64(salt)}${ToB64(hash)}";
    }

    public static PasswordVerification Verify(string password, string phc)
    {
        if (!TryParse(phc, out var iterations, out var salt, out var expected))
        {
            return PasswordVerification.Failed;
        }

        var actual = Derive(password, salt, iterations, expected.Length);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            return PasswordVerification.Failed;
        }

        return iterations < Iterations ? PasswordVerification.SuccessRehashNeeded : PasswordVerification.Success;
    }

    /// <summary>macOS에서 들어온 한글은 자모가 풀린 NFD일 수 있어 NFC로 맞춘 뒤 해시한다.</summary>
    private static byte[] Derive(string password, byte[] salt, int iterations, int length) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)),
            salt,
            iterations,
            HashAlgorithmName.SHA512,
            length);

    private static bool TryParse(string phc, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = [];
        hash = [];

        var parts = phc.Split('$');
        if (parts.Length != 5 || parts[0].Length != 0 || parts[1] != AlgorithmId || !parts[2].StartsWith("i=", StringComparison.Ordinal))
        {
            return false;
        }

        if (!int.TryParse(parts[2].AsSpan(2), out iterations) || iterations < 1 || iterations > MaxIterations)
        {
            return false;
        }

        try
        {
            salt = FromB64(parts[3]);
            hash = FromB64(parts[4]);
        }
        catch (FormatException)
        {
            return false;
        }

        return salt.Length > 0 && hash.Length > 0;
    }

    private static string ToB64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] FromB64(string text) =>
        Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
}
