using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Rana.Api.Auth;
using Rana.Api.Features.Auth;
using Rana.Core.Entities;
using Rana.Core.Security;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>인증: 누구인지 확인하는 단계. 위조, 변조, 만료, 끝난 세션이 모두 막히는지 본다.</summary>
public sealed class AuthenticationTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    /// <summary>진짜 키와 진짜 클레임으로 토큰을 만들고, 한 가지만 바꿔 본다.</summary>
    private async Task<(HttpClient Client, string Token)> ForgedTokenAsync(string kind)
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        var real = await LoginTokensAsync(client, "desk", Password);
        var claims = new JsonWebTokenHandler().ReadJsonWebToken(real.AccessToken).Claims
            .Where(c => c.Type is RanaClaims.Subject or RanaClaims.SecurityStamp or RanaClaims.SessionId)
            .ToList();
        var key = _factory.Services.GetRequiredService<JwtSettings>().SigningKey;
        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = JwtSettings.Issuer,
            Audience = JwtSettings.Audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now,
            NotBefore = now,
            Expires = now + TimeSpan.FromMinutes(15),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        };

        switch (kind)
        {
            case "other-key":
                descriptor.SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(64)), SecurityAlgorithms.HmacSha256);
                break;
            case "alg-none":
                descriptor.SigningCredentials = null;
                break;
            case "wrong-issuer":
                descriptor.Issuer = "someone-else";
                break;
            case "wrong-audience":
                descriptor.Audience = "someone-else";
                break;
            case "expired":
                // 허용 오차(ClockSkew)가 30초라 그보다 넉넉히 지난 것으로 만든다.
                descriptor.IssuedAt = now - TimeSpan.FromMinutes(20);
                descriptor.NotBefore = now - TimeSpan.FromMinutes(20);
                descriptor.Expires = now - TimeSpan.FromSeconds(60);
                break;
        }

        return (client, new JsonWebTokenHandler().CreateToken(descriptor));
    }

    [Fact]
    public async Task A_token_built_the_same_way_with_the_real_key_is_accepted()
    {
        // 아래 위조 테스트가 "만드는 방법이 틀려서" 실패하는 것이 아님을 보이는 대조군.
        var (client, token) = await ForgedTokenAsync("control");

        var response = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("other-key")]
    [InlineData("alg-none")]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-audience")]
    [InlineData("expired")]
    public async Task Forged_or_altered_access_tokens_are_rejected(string kind)
    {
        var (client, token) = await ForgedTokenAsync(kind);

        var response = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", token));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Tampered_session_cookie_is_rejected()
    {
        await _factory.CreateUserAsync("web", Password);
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var cookie = CookieFrom(await LoginAsync(client, "web", Password), "rana_session");

        var original = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
        original.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(original)).StatusCode);

        var middle = cookie.Length / 2;
        var tampered = cookie[..middle] + (cookie[middle] == 'A' ? 'B' : 'A') + cookie[(middle + 1)..];
        var altered = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
        altered.Headers.Add("Cookie", tampered);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(altered)).StatusCode);
    }

    [Fact]
    public async Task Deleted_user_loses_every_session_at_once()
    {
        await _factory.CreateUserAsync("gone", Password);
        var web = _factory.CreateClient();
        await LoginAsync(web, "gone", Password);
        var tokens = await LoginTokensAsync(_factory.CreateClient(), "gone", Password);

        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "gone").DeletedAt = DateTime.UtcNow);

        Assert.Equal(HttpStatusCode.Unauthorized, (await web.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", tokens.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken })).StatusCode);
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(await LoginAsync(_factory.CreateClient(), "gone", Password)));
    }

    [Fact]
    public async Task Bot_cannot_sign_in_even_with_a_password()
    {
        // 봇은 로그인하지 않는다. 혹시 비밀번호가 들어 있어도 없는 아이디와 같은 응답이다.
        await _factory.WithDbAsync(db => db.Users.Add(new User
        {
            Type = UserType.Bot,
            Username = "helper",
            NormalizedUsername = "helper",
            PasswordHash = PasswordHasher.Hash(Password),
        }));

        var response = await LoginAsync(_factory.CreateClient(), "helper", Password);

        Assert.Equal("invalid_credentials", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Expired_one_time_password_is_reported_only_when_it_matches()
    {
        var created = await _factory.CreateUserAsync("newbie", password: null);
        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "newbie").PasswordExpiresAt = DateTime.UtcNow - TimeSpan.FromMinutes(1));

        var right = await LoginAsync(_factory.CreateClient(), "newbie", created.OneTimePassword!);
        var wrong = await LoginAsync(_factory.CreateClient(), "newbie", "not the one time password");

        Assert.Equal("one_time_password_expired", await ProblemCodeAsync(right));
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(wrong));
    }

    [Fact]
    public async Task Expired_refresh_token_is_rejected_without_touching_other_sessions()
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        var laptop = await LoginTokensAsync(client, "desk", Password);
        var phone = await LoginTokensAsync(client, "desk", Password, "app");
        var laptopSession = SessionIdOf(laptop.AccessToken);
        await _factory.WithDbAsync(db => db.RefreshTokens.Single(t => t.SessionId == laptopSession).ExpiresAt = DateTime.UtcNow - TimeSpan.FromMinutes(1));

        var expired = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = laptop.RefreshToken });
        var other = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = phone.RefreshToken });

        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    public async Task Bearer_wins_over_a_cookie()
    {
        await _factory.CreateUserAsync("alice", Password);
        await _factory.CreateUserAsync("bob", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "alice", Password);
        var bob = await LoginTokensAsync(_factory.CreateClient(), "bob", Password);

        var me = await browser.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", bob.AccessToken));

        Assert.Equal("bob", (await me.Content.ReadFromJsonAsync<UserResponse>())!.Username);
    }

    [Fact]
    public async Task Bad_bearer_does_not_fall_back_to_the_cookie()
    {
        await _factory.CreateUserAsync("alice", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "alice", Password);

        var response = await browser.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", "not-a-jwt"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Other_authorization_schemes_use_the_cookie_and_still_need_csrf()
    {
        await _factory.CreateUserAsync("alice", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "alice", Password);
        browser.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("alice:x")));

        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
        var change = await browser.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = "another long password" });
        Assert.Equal("csrf_token_invalid", await ProblemCodeAsync(change));
    }

    [Fact]
    public async Task Lockout_ends_when_its_time_passes()
    {
        // 선점 쿼리는 SQL에서 날짜를 비교한다. SQLite에서는 TEXT 비교라서, 지난 잠금과 남은 잠금을 맞게 가르는지 본다.
        await _factory.CreateUserAsync("locked", Password);

        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "locked").LockoutEnd = DateTime.UtcNow + TimeSpan.FromMinutes(10));
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(await LoginAsync(_factory.CreateClient(), "locked", Password)));

        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "locked").LockoutEnd = DateTime.UtcNow - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(_factory.CreateClient(), "locked", Password)).StatusCode);
    }

    [Fact]
    public async Task Login_rejects_what_an_html_form_could_send()
    {
        // /login에는 CSRF 필터가 없다. HTML 폼이 보낼 수 있는 형식(text/plain 등)을 받지 않는 것으로 막는다.
        var response = await _factory.CreateClient().PostAsync("/api/v1/auth/login",
            new StringContent("{\"username\":\"a\",\"password\":\"b\"}", Encoding.UTF8, "text/plain"));

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal("invalid_request", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Cross_origin_preflight_is_not_allowed()
    {
        var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/auth/login");
        preflight.Headers.Add("Origin", "https://evil.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "content-type");

        var response = await _factory.CreateClient().SendAsync(preflight);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Cookies_carry_the_safe_attributes()
    {
        await _factory.CreateUserAsync("web", Password);
        var https = _factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        var session = CookieAttributes(await LoginAsync(https, "web", Password), "rana_session");
        Assert.Contains("httponly", session);
        Assert.Contains("samesite=lax", session);
        Assert.Contains("secure", session);

        var csrf = CookieAttributes(await https.GetAsync("/api/v1/auth/csrf"), "rana_csrf");
        Assert.Contains("samesite=strict", csrf);

        // HTTP로 들어온 요청에는 Secure를 붙이지 않는다 (공인 인증서 없이 쓰는 설치).
        var plain = CookieAttributes(await LoginAsync(_factory.CreateClient(), "web", Password), "rana_session");
        Assert.DoesNotContain("secure", plain);
    }

    [Fact]
    public async Task Changing_password_signs_out_other_browsers()
    {
        await _factory.CreateUserAsync("web", Password);
        var here = _factory.CreateClient();
        var there = _factory.CreateClient();
        await LoginAsync(here, "web", Password);
        await LoginAsync(there, "web", Password);
        await UseCsrfAsync(here);

        var changed = await here.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = "another long password" });

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await here.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await there.GetAsync("/api/v1/me")).StatusCode);
    }

    /// <summary>값은 빼고 속성만 (소문자). 값에 우연히 "secure" 같은 글자가 들어 있어도 헷갈리지 않게.</summary>
    private static string[] CookieAttributes(HttpResponseMessage response, string name) =>
        response.Headers.GetValues("Set-Cookie")
            .Single(c => c.StartsWith(name + "=", StringComparison.Ordinal))
            .Split(';').Skip(1)
            .Select(a => a.Trim().ToLowerInvariant())
            .ToArray();
}
