using Rana.Core.Accounts;

namespace Rana.Api.Tests;

public sealed class UsernameTests
{
    [Theory]
    [InlineData("LegenLee")]
    [InlineData("rana.furuhata")]
    [InlineData("rana_poc")]
    [InlineData("rana-poc")]
    [InlineData("rana1")]
    [InlineData("r2d2")]
    [InlineData("a")]
    public void Accepts_valid_usernames(string value)
    {
        Assert.Equal(UsernameValidation.Valid, Username.Validate(value));
    }

    [Theory]
    [InlineData("183")] // 숫자로 시작
    [InlineData("1rana")]
    [InlineData(".rana")] // 기호로 시작
    [InlineData("-rana")]
    [InlineData("rana.")] // 기호로 끝남 (멘션 뒤 마침표와 헷갈림)
    [InlineData("rana_")]
    [InlineData("rana..poc")] // 기호 연속
    [InlineData("rana._poc")]
    [InlineData("라나")] // ASCII가 아님
    [InlineData("rüna")]
    [InlineData("rana١")]
    [InlineData("rana poc")]
    [InlineData("rana@poc")]
    [InlineData("rana\n")]
    public void Rejects_invalid_format(string value)
    {
        Assert.Equal(UsernameValidation.InvalidFormat, Username.Validate(value));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("Admin")]
    [InlineData("SYSTEM")]
    [InlineData("rana")]
    [InlineData("everyone")]
    public void Rejects_reserved_names_in_any_case(string value)
    {
        Assert.Equal(UsernameValidation.Reserved, Username.Validate(value));
    }

    [Fact]
    public void Rejects_empty_and_too_long()
    {
        Assert.Equal(UsernameValidation.Empty, Username.Validate(""));
        Assert.Equal(UsernameValidation.Valid, Username.Validate(new string('a', Username.MaxLength)));
        Assert.Equal(UsernameValidation.TooLong, Username.Validate(new string('a', Username.MaxLength + 1)));
    }

    [Fact]
    public void Normalize_ignores_case()
    {
        Assert.Equal(Username.Normalize("LegenLee"), Username.Normalize("legenlee"));
        Assert.Equal("legenlee", Username.Normalize("LegenLee"));
    }
}
