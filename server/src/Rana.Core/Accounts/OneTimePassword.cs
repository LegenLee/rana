using System.Security.Cryptography;

namespace Rana.Core.Accounts;

/// <summary>
/// 관리자가 보고 전해 주는 일회용 비밀번호. 옮겨 적기 쉽게 헷갈리는 글자(0 O, 1 l I)를 뺐다.
/// </summary>
public static class OneTimePassword
{
    public const int Length = 16;
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(72);

    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    public static string Generate() => new(RandomNumberGenerator.GetItems<char>(Alphabet, Length));
}
