using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Rana.Api.Features.Auth;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>내 프로필 수정 (PATCH /me).</summary>
public sealed class ProfileTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string Me = "/api/v1/me";
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<HttpClient> SignedInAsync(string username, string? password = Password)
    {
        var created = await _factory.CreateUserAsync(username, password);
        var client = _factory.CreateClient();
        (await LoginAsync(client, username, password ?? created.OneTimePassword!)).EnsureSuccessStatusCode();
        await UseCsrfAsync(client);
        return client;
    }

    [Fact]
    public async Task A_user_edits_their_own_profile()
    {
        var client = await SignedInAsync("member");

        var response = await client.PatchAsJsonAsync(Me, new { name = "  Member  ", email = "member@example.com", locale = "en-US", timeZone = "Asia/Seoul" });

        var user = await response.Content.ReadFromJsonAsync<UserResponse>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("Member", "member@example.com", "en-US", "Asia/Seoul"), (user!.Name, user.Email, user.Locale, user.TimeZone));
        Assert.Equal("Member", (await client.GetFromJsonAsync<UserResponse>(Me))!.Name);
    }

    [Theory]
    [InlineData("name", 257, "name_too_long")]
    [InlineData("email", "not-an-email", "email_invalid")]
    [InlineData("locale", "korean!", "locale_invalid")]
    [InlineData("timeZone", "Korea Standard Time", "time_zone_invalid")]
    public async Task Own_edits_follow_the_same_rules(string field, object value, string code)
    {
        var client = await SignedInAsync("member");
        var body = new Dictionary<string, object?> { ["name"] = "After", [field] = value is int length ? new string('a', length) : value };

        var response = await client.PatchAsJsonAsync(Me, body);

        Assert.Equal(code, await ProblemCodeAsync(response));
        Assert.Null((await client.GetFromJsonAsync<UserResponse>(Me))!.Name);
    }

    [Fact]
    public async Task Someone_elses_email_is_refused()
    {
        var other = await SignedInAsync("other");
        await other.PatchAsJsonAsync(Me, new { email = "taken@example.com" });
        var client = await SignedInAsync("member");

        var response = await client.PatchAsJsonAsync(Me, new { email = "Taken@Example.com" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("email_taken", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Admin_flag_and_username_cannot_be_set_here()
    {
        var client = await SignedInAsync("member");

        var response = await client.PatchAsJsonAsync(Me, new { isAdmin = true, username = "renamed", name = "Member" });

        var user = await response.Content.ReadFromJsonAsync<UserResponse>();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(("member", false), (user!.Username, user.IsAdmin));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/admin/users")).StatusCode);
    }

    [Fact]
    public async Task A_new_language_applies_from_that_response_on()
    {
        var client = await SignedInAsync("member");
        client.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("en"));
        Assert.Equal("en", (await client.GetAsync(Me)).Content.Headers.ContentLanguage.Single());

        var changed = await client.PatchAsJsonAsync(Me, new { locale = "ko-KR" });
        var invalid = await client.PatchAsJsonAsync(Me, new { email = "not-an-email" });

        Assert.Equal("ko", changed.Content.Headers.ContentLanguage.Single());
        Assert.Equal("ko", invalid.Content.Headers.ContentLanguage.Single());
        Assert.Contains("이메일", await invalid.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Clearing_the_language_falls_back_as_a_new_request_would()
    {
        // 서버 기본 ko, 사용자 en, 브라우저는 지원하지 않는 fr. 언어를 지우면 이 응답부터 기본 언어다.
        await _factory.CreateUserAsync("member", Password, locale: "en");
        var client = _factory.CreateClient();
        await LoginAsync(client, "member", Password);
        await UseCsrfAsync(client);
        client.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("fr"));
        Assert.Equal("en", (await client.GetAsync(Me)).Content.Headers.ContentLanguage.Single());

        var cleared = await client.PatchAsJsonAsync(Me, new { locale = (string?)null });

        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Equal("ko", cleared.Content.Headers.ContentLanguage.Single());
        Assert.Equal("ko", (await client.GetAsync(Me)).Content.Headers.ContentLanguage.Single());
    }

    [Fact]
    public async Task Cookies_need_csrf_but_bearer_tokens_do_not()
    {
        await _factory.CreateUserAsync("member", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "member", Password);
        var tokens = await LoginTokensAsync(_factory.CreateClient(), "member", Password);

        var cookie = await browser.PatchAsJsonAsync(Me, new { name = "Member" });
        var bearer = await browser.SendAsync(Bearer(HttpMethod.Patch, Me, tokens.AccessToken, new { name = "Member" }));

        Assert.Equal("csrf_token_invalid", await ProblemCodeAsync(cookie));
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
    }

    [Fact]
    public async Task The_profile_can_be_set_before_the_password_is_changed()
    {
        var client = await SignedInAsync("newbie", password: null);
        Assert.True((await client.GetFromJsonAsync<UserResponse>(Me))!.MustChangePassword);

        var response = await client.PatchAsJsonAsync(Me, new { name = "Newbie", timeZone = "Asia/Seoul" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Newbie", (await response.Content.ReadFromJsonAsync<UserResponse>())!.Name);
    }
}
