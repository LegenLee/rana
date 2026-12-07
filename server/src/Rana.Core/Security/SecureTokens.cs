using System.Security.Cryptography;
using System.Text;

namespace Rana.Core.Security;

/// <summary>
/// 갱신 토큰과 PAT처럼 DB에 해시만 남기는 무작위 토큰. 원문은 발급할 때 한 번만 돌려준다.
/// 토큰 자체가 256비트 무작위 값이라 느린 해시가 필요 없고, SHA-256으로 충분하다.
/// </summary>
public static class SecureTokens
{
    public static string Create(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
