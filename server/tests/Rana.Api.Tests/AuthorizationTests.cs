using System.Net;
using System.Net.Http.Json;
using Rana.Api.Features.Admin;
using Rana.Api.Features.Auth;
using Rana.Core.Entities;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>인가: 확인된 사용자가 그 일을 해도 되는지. 권한이 바뀌면 이미 로그인한 세션에도 바로 반영되는지 본다.</summary>
public sealed class AuthorizationTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Demoted_admin_loses_admin_api_on_the_next_request()
    {
        await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var client = _factory.CreateClient();
        await LoginAsync(client, "boss", Password);
        await UseCsrfAsync(client);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/admin/users", new { username = "first" })).StatusCode);

        // 강등 API는 아직 없다. 관리자 여부는 요청마다 DB에서 읽으므로 DB만 바꾸어도 바로 막혀야 한다.
        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "boss").IsAdmin = false);

        var response = await client.PostAsJsonAsync("/api/v1/admin/users", new { username = "second" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Anonymous_admin_requests_are_unauthorized_not_forbidden()
    {
        var client = _factory.CreateClient();

        var noCookie = await client.PostAsJsonAsync("/api/v1/admin/users", new { username = "someone" });
        var badBearer = await client.SendAsync(Bearer(HttpMethod.Post, "/api/v1/admin/users", "not-a-jwt", new { username = "someone" }));

        Assert.Equal(HttpStatusCode.Unauthorized, noCookie.StatusCode);
        Assert.Equal("unauthorized", await ProblemCodeAsync(noCookie));
        Assert.Equal(HttpStatusCode.Unauthorized, badBearer.StatusCode);
        Assert.Equal("unauthorized", await ProblemCodeAsync(badBearer));
        Assert.Equal("Bearer", badBearer.Headers.WwwAuthenticate.Single().Scheme);
    }

    [Fact]
    public async Task Member_cannot_reissue_a_one_time_password()
    {
        var target = await _factory.CreateUserAsync("target", Password);
        await _factory.CreateUserAsync("member", Password);
        var client = _factory.CreateClient();
        await LoginAsync(client, "member", Password);
        await UseCsrfAsync(client);

        var response = await client.PostAsync($"/api/v1/admin/users/{target.User.Id}/one-time-password", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ProblemCodeAsync(response));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("deleted")]
    [InlineData("bot")]
    public async Task One_time_password_is_only_for_living_people(string kind)
    {
        await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var id = Guid.CreateVersion7();
        switch (kind)
        {
            case "deleted":
                id = (await _factory.CreateUserAsync("gone", Password)).User.Id;
                await _factory.WithDbAsync(db => db.Users.Single(u => u.Id == id).DeletedAt = DateTime.UtcNow);
                break;
            case "bot":
                await _factory.WithDbAsync(db => db.Users.Add(new User { Id = id, Type = UserType.Bot, Username = "helper", NormalizedUsername = "helper" }));
                break;
        }

        var client = _factory.CreateClient();
        await LoginAsync(client, "boss", Password);
        await UseCsrfAsync(client);
        var response = await client.PostAsync($"/api/v1/admin/users/{id}/one-time-password", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("user_not_found", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Reissued_one_time_password_ends_every_session_and_lifts_the_lock()
    {
        await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var target = await _factory.CreateUserAsync("target", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "target", Password);
        var desktop = await LoginTokensAsync(_factory.CreateClient(), "target", Password);
        await _factory.WithDbAsync(db =>
        {
            var user = db.Users.Single(u => u.Id == target.User.Id);
            user.FailedLoginCount = AuthService.MaxFailedAttempts;
            user.LockoutEnd = DateTime.UtcNow + TimeSpan.FromMinutes(10);
        });

        var admin = _factory.CreateClient();
        await LoginAsync(admin, "boss", Password);
        await UseCsrfAsync(admin);
        var issued = await admin.PostAsync($"/api/v1/admin/users/{target.User.Id}/one-time-password", null);
        var oneTimePassword = (await issued.Content.ReadFromJsonAsync<OneTimePasswordResponse>())!.OneTimePassword;

        var other = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", desktop.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = desktop.RefreshToken })).StatusCode);
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(await LoginAsync(other, "target", Password)));

        // 잠금이 풀려 있어 새 일회용 비밀번호로 바로 들어온다 (위에서 틀린 한 번은 잠금에 모자란다).
        var login = await LoginAsync(other, "target", oneTimePassword);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True((await login.Content.ReadFromJsonAsync<LoginResponse>())!.User.MustChangePassword);
    }

    [Fact]
    public async Task Csrf_token_needs_a_signed_in_user()
    {
        var response = await _factory.CreateClient().GetAsync("/api/v1/auth/csrf");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Csrf_token_from_the_previous_user_of_a_browser_is_refused()
    {
        await _factory.CreateUserAsync("alice", Password);
        await _factory.CreateUserAsync("bob", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "alice", Password);
        await UseCsrfAsync(browser);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/v1/auth/logout", null)).StatusCode);

        // 같은 브라우저에서 bob이 로그인한다. 헤더에는 alice 때 받은 토큰이 그대로 실려 있다.
        await LoginAsync(browser, "bob", Password);
        var response = await browser.PostAsync("/api/v1/auth/logout", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("csrf_token_invalid", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Before_changing_password_a_user_can_still_see_themselves_and_leave()
    {
        var created = await _factory.CreateUserAsync("newbie", password: null);
        var oneTimePassword = created.OneTimePassword!;

        var browser = _factory.CreateClient();
        await LoginAsync(browser, "newbie", oneTimePassword);
        await UseCsrfAsync(browser);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);

        // 기기 목록은 비밀번호를 바꾼 뒤에 쓴다.
        var sessions = await browser.GetAsync("/api/v1/me/sessions");
        Assert.Equal(HttpStatusCode.Forbidden, sessions.StatusCode);
        Assert.Equal("password_change_required", await ProblemCodeAsync(sessions));

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/v1/auth/logout", null)).StatusCode);

        // 데스크톱과 앱은 15분마다 갱신해야 하므로, 비밀번호를 바꾸는 동안에도 갱신은 된다.
        var desktop = _factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "newbie", oneTimePassword);
        var refreshed = await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
    }
}
