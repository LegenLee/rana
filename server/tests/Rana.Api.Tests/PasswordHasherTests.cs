using System.Security.Cryptography;
using System.Text;
using Rana.Core.Security;

namespace Rana.Api.Tests;

public sealed class PasswordHasherTests
{
    [Fact]
    public void Hash_uses_phc_format_and_verifies()
    {
        var phc = PasswordHasher.Hash("correct horse battery staple");

        Assert.StartsWith($"$pbkdf2-sha512$i={PasswordHasher.Iterations}$", phc);
        Assert.Equal(5, phc.Split('$').Length);
        Assert.Equal(PasswordVerification.Success, PasswordHasher.Verify("correct horse battery staple", phc));
        Assert.Equal(PasswordVerification.Failed, PasswordHasher.Verify("wrong", phc));
    }

    [Fact]
    public void Korean_password_matches_in_nfc_and_nfd()
    {
        var nfc = "비밀번호".Normalize(NormalizationForm.FormC);
        var nfd = "비밀번호".Normalize(NormalizationForm.FormD);
        Assert.NotEqual(nfc, nfd);

        var phc = PasswordHasher.Hash(nfd);

        Assert.Equal(PasswordVerification.Success, PasswordHasher.Verify(nfc, phc));
    }

    [Fact]
    public void Weaker_hash_asks_for_rehash()
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes("pw"), salt, 1000, HashAlgorithmName.SHA512, 32);
        var weak = $"$pbkdf2-sha512$i=1000${Convert.ToBase64String(salt).TrimEnd('=')}${Convert.ToBase64String(hash).TrimEnd('=')}";

        Assert.Equal(PasswordVerification.SuccessRehashNeeded, PasswordHasher.Verify("pw", weak));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain-text")]
    [InlineData("$bcrypt$i=10$abc$def")]
    [InlineData("$pbkdf2-sha512$i=0$abc$def")]
    [InlineData("$pbkdf2-sha512$i=210000$!!!$def")]
    public void Malformed_hash_fails(string phc)
    {
        Assert.Equal(PasswordVerification.Failed, PasswordHasher.Verify("pw", phc));
    }
}
