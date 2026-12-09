using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Features.Auth;
using Rana.Api.Features.Sessions;
using Rana.Core.Entities;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>로그인 세션(sessions 테이블). 웹 쿠키와 데스크톱·앱 토큰이 모두 세션 하나에 묶이고, 세션이 끝나면 함께 막힌다.</summary>
public sealed class SessionTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private Task<UserSession[]> SessionsOfAsync(string username) =>
        _factory.QueryDbAsync(db => db.Sessions
            .Where(s => s.UserId == db.Users.Single(u => u.NormalizedUsername == username).Id)
            .OrderBy(s => s.CreatedAt)
            .ToArray());

    private Task<UserSession> SessionAsync(Guid id) => _factory.QueryDbAsync(db => db.Sessions.Single(s => s.Id == id));

    /// <summary>쿠키를 직접 실어 보내는 요청. 브라우저의 쿠키 상자와 상관없이 그 쿠키 하나만 시험한다.</summary>
    private async Task<HttpStatusCode> MeWithCookieAsync(string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/me");
        request.Headers.Add("Cookie", cookie);
        return (await _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }).SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task Cookie_copied_before_logout_no_longer_works()
    {
        await _factory.CreateUserAsync("web", Password);
        var browser = _factory.CreateClient();
        var cookie = CookieFrom(await LoginAsync(browser, "web", Password), "rana_session");
        await UseCsrfAsync(browser);
        Assert.Equal(HttpStatusCode.OK, await MeWithCookieAsync(cookie));

        Assert.Equal(HttpStatusCode.NoContent, (await browser.PostAsync("/api/v1/auth/logout", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await MeWithCookieAsync(cookie));
    }

    [Fact]
    public async Task Logging_out_one_device_leaves_the_others()
    {
        await _factory.CreateUserAsync("many", Password);
        var leaving = _factory.CreateClient();
        var staying = _factory.CreateClient();
        await LoginAsync(leaving, "many", Password);
        await LoginAsync(staying, "many", Password);
        var desktop = _factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "many", Password);
        await UseCsrfAsync(leaving);

        Assert.Equal(HttpStatusCode.NoContent, (await leaving.PostAsync("/api/v1/auth/logout", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await leaving.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staying.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await desktop.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", tokens.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken })).StatusCode);
    }

    [Fact]
    public async Task Desktop_logout_ends_its_access_and_refresh_tokens()
    {
        await _factory.CreateUserAsync("desk", Password);
        var desktop = _factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "desk", Password);

        Assert.Equal(HttpStatusCode.NoContent, (await desktop.SendAsync(Bearer(HttpMethod.Post, "/api/v1/auth/logout", tokens.AccessToken))).StatusCode);

        // 액세스 토큰이 15분 안 지났어도 세션이 끝났으니 바로 막힌다.
        Assert.Equal(HttpStatusCode.Unauthorized, (await desktop.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", tokens.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken })).StatusCode);
    }

    [Fact]
    public async Task Logout_is_undone_when_its_refresh_tokens_cannot_be_revoked()
    {
        using var factory = new RanaApiFactory(services: AuditTestKit.With(new FailOnCommandInterceptor(
            sql => sql.Contains("UPDATE \"refresh_tokens\"", StringComparison.Ordinal))));
        await factory.CreateUserAsync("desk", Password);
        var desktop = factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "desk", Password);

        var response = await desktop.SendAsync(Bearer(HttpMethod.Post, "/api/v1/auth/logout", tokens.AccessToken));

        // 세션만 끝나고 갱신 토큰은 살아 있는 반쪽 상태가 아니라, 둘 다 그대로라 다시 로그아웃할 수 있다.
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await desktop.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", tokens.AccessToken))).StatusCode);
    }

    [Fact]
    public async Task Refresh_is_undone_when_its_new_token_cannot_be_saved()
    {
        var failing = new FailAddingInterceptor<RefreshToken> { Armed = false };
        using var factory = new RanaApiFactory(services: AuditTestKit.With(failing));
        await factory.CreateUserAsync("desk", Password);
        var desktop = factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "desk", Password);

        failing.Armed = true;
        var failed = await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken });
        failing.Armed = false;

        // 옛 토큰이 "바뀌었는데 새 토큰은 없는" 상태로 남지 않아, 같은 토큰으로 다시 갱신할 수 있다.
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken })).StatusCode);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("revoked")]
    public async Task Ended_session_rows_shut_out_cookies_and_tokens(string how)
    {
        await _factory.CreateUserAsync("user", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "user", Password);
        var desktop = _factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "user", Password);

        await _factory.WithDbAsync(db =>
        {
            foreach (var session in db.Sessions)
            {
                if (how is "expired")
                {
                    session.ExpiresAt = DateTime.UtcNow - TimeSpan.FromMinutes(1);
                }
                else
                {
                    session.RevokedAt = DateTime.UtcNow;
                }
            }
        });

        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await desktop.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", tokens.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken })).StatusCode);
    }

    [Fact]
    public async Task Changing_password_on_the_web_ends_every_other_session_row()
    {
        await _factory.CreateUserAsync("user", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "user", Password);
        await LoginAsync(_factory.CreateClient(), "user", Password);
        await LoginTokensAsync(_factory.CreateClient(), "user", Password);
        await UseCsrfAsync(browser);
        var current = (await SessionsAsync(browser)).Single(s => s.Current).Id;

        await browser.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = "another long password" });

        var sessions = await SessionsOfAsync("user");
        Assert.Equal(3, sessions.Length);
        Assert.All(sessions, s => Assert.Equal(s.Id == current, s.RevokedAt is null));
        Assert.Equal(0, await _factory.QueryDbAsync(db => db.RefreshTokens.Count(t => t.RevokedAt == null)));
    }

    [Fact]
    public async Task Changing_password_on_a_desktop_ends_every_session_row()
    {
        await _factory.CreateUserAsync("user", Password);
        await LoginAsync(_factory.CreateClient(), "user", Password);
        var desktop = _factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "user", Password);

        var changed = await desktop.SendAsync(Bearer(HttpMethod.Post, "/api/v1/auth/change-password", tokens.AccessToken,
            new { currentPassword = Password, newPassword = "another long password" }));

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.All(await SessionsOfAsync("user"), s => Assert.NotNull(s.RevokedAt));
        Assert.Equal(0, await _factory.QueryDbAsync(db => db.RefreshTokens.Count(t => t.RevokedAt == null)));
    }

    [Fact]
    public async Task Reissuing_a_one_time_password_ends_every_session_row()
    {
        await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var target = await _factory.CreateUserAsync("user", Password);
        await LoginAsync(_factory.CreateClient(), "user", Password);
        await LoginTokensAsync(_factory.CreateClient(), "user", Password);
        var admin = _factory.CreateClient();
        await LoginAsync(admin, "boss", Password);
        await UseCsrfAsync(admin);

        var issued = await admin.PostAsync($"/api/v1/admin/users/{target.User.Id}/one-time-password", null);

        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);
        Assert.All(await SessionsOfAsync("user"), s => Assert.NotNull(s.RevokedAt));
        Assert.Single(await SessionsOfAsync("boss"), s => s.RevokedAt is null);
    }

    [Fact]
    public async Task Detected_theft_ends_every_session_row()
    {
        await _factory.CreateUserAsync("user", Password);
        await LoginAsync(_factory.CreateClient(), "user", Password);
        var desktop = _factory.CreateClient();
        var first = await LoginTokensAsync(desktop, "user", Password);
        await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });
        await _factory.WithDbAsync(db => db.RefreshTokens.Single(t => t.ReplacedById != null).RevokedAt =
            DateTime.UtcNow - TokenService.ReplayGracePeriod - TimeSpan.FromSeconds(1));

        await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });

        Assert.All(await SessionsOfAsync("user"), s => Assert.NotNull(s.RevokedAt));
    }

    [Fact]
    public async Task Replaying_a_token_from_an_ended_session_does_not_end_the_others()
    {
        // 수상한 노트북을 끊었는데, 그 노트북의 옛 토큰을 가진 사람이 나중에 보내도 다른 기기는 살아 있어야 한다.
        await _factory.CreateUserAsync("user", Password);
        var laptop = _factory.CreateClient();
        var first = await LoginTokensAsync(laptop, "user", Password);
        var second = (await (await laptop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken }))
            .Content.ReadFromJsonAsync<LoginResponse>())!.Tokens!;
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "user", Password);
        await UseCsrfAsync(browser);
        Assert.Equal(HttpStatusCode.NoContent, (await browser.DeleteAsync($"/api/v1/me/sessions/{SessionIdOf(second.AccessToken)}")).StatusCode);
        await _factory.WithDbAsync(db => db.RefreshTokens.Single(t => t.ReplacedById != null).RevokedAt =
            DateTime.UtcNow - TokenService.ReplayGracePeriod - TimeSpan.FromSeconds(1));

        var replayed = await laptop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });

        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
        Assert.Single(await SessionsOfAsync("user"), s => s.RevokedAt is null);
    }

    [Fact]
    public async Task Web_session_cannot_slide_past_ninety_days()
    {
        await _factory.CreateUserAsync("web", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "web", Password);
        var id = (await SessionsOfAsync("web")).Single().Id;

        // 85일 전에 로그인했으면 14일을 밀어도 90일째에서 멈춘다.
        var createdAt = DateTime.UtcNow - TimeSpan.FromDays(85);
        await _factory.WithDbAsync(db =>
        {
            var session = db.Sessions.Single(s => s.Id == id);
            session.CreatedAt = createdAt;
            session.LastSeenAt = DateTime.UtcNow - TimeSpan.FromHours(1);
        });
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(createdAt + SessionService.WebMaxLifetime, (await SessionAsync(id)).ExpiresAt);

        // 그날이 지나면 쓰고 있어도 다시 로그인해야 한다.
        await _factory.WithDbAsync(db => db.Sessions.Single(s => s.Id == id).ExpiresAt = DateTime.UtcNow - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Purge_removes_old_rows_but_keeps_what_theft_detection_needs()
    {
        await _factory.CreateUserAsync("user", Password);
        var client = _factory.CreateClient();

        // 살아 있는 세션: 교체된 토큰(만료 전)과 지금 토큰이 있다.
        var first = await LoginTokensAsync(client, "user", Password);
        await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });
        var alive = SessionIdOf(first.AccessToken);
        // 살아 있지만 토큰이 만료된 세션.
        var stale = SessionIdOf((await LoginTokensAsync(client, "user", Password)).AccessToken);
        // 끝난 지 오래된 세션 둘(폐기, 만료)과 막 끝난 세션 하나.
        var revokedLongAgo = SessionIdOf((await LoginTokensAsync(client, "user", Password)).AccessToken);
        var expiredLongAgo = SessionIdOf((await LoginTokensAsync(client, "user", Password)).AccessToken);
        var revokedRecently = SessionIdOf((await LoginTokensAsync(client, "user", Password)).AccessToken);
        var longAgo = DateTime.UtcNow - SessionService.EndedRetention - TimeSpan.FromDays(1);
        await _factory.WithDbAsync(db =>
        {
            db.RefreshTokens.Single(t => t.SessionId == stale).ExpiresAt = DateTime.UtcNow - TimeSpan.FromMinutes(1);
            db.Sessions.Single(s => s.Id == revokedLongAgo).RevokedAt = longAgo;
            db.Sessions.Single(s => s.Id == expiredLongAgo).ExpiresAt = longAgo;
            db.Sessions.Single(s => s.Id == revokedRecently).RevokedAt = DateTime.UtcNow - TimeSpan.FromDays(1);
        });

        (int Sessions, int RefreshTokens) purged;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            purged = await scope.ServiceProvider.GetRequiredService<SessionService>().PurgeAsync(CancellationToken.None);
        }

        Assert.Equal(2, purged.Sessions);
        Assert.Equal(1, purged.RefreshTokens);
        Assert.Equal([alive, stale, revokedRecently], (await SessionsOfAsync("user")).Select(s => s.Id));
        Assert.Equal(2, await _factory.QueryDbAsync(db => db.RefreshTokens.Count(t => t.SessionId == alive)));
        Assert.Equal(0, await _factory.QueryDbAsync(db => db.RefreshTokens.Count(t => t.SessionId == stale || t.SessionId == revokedLongAgo || t.SessionId == expiredLongAgo)));
        Assert.Equal(1, await _factory.QueryDbAsync(db => db.RefreshTokens.Count(t => t.SessionId == revokedRecently)));
    }

    [Fact]
    public async Task Cookie_lasts_until_the_cap_and_the_session_row_decides_the_rest()
    {
        // 쿠키는 세션 id만 나른다. 만료(14일 슬라이딩, 90일 상한)는 서버의 세션 행이 정하므로 쿠키는 다시 발급하지 않는다.
        await _factory.CreateUserAsync("web", Password);
        var browser = _factory.CreateClient();
        var before = DateTimeOffset.UtcNow;

        var login = await LoginAsync(browser, "web", Password);

        var expires = login.Headers.GetValues("Set-Cookie")
            .Single(c => c.StartsWith("rana_session=", StringComparison.Ordinal))
            .Split(';').Select(a => a.Trim())
            .Single(a => a.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))["expires=".Length..];
        var expected = before + SessionService.WebMaxLifetime;
        Assert.InRange(DateTimeOffset.Parse(expires, CultureInfo.InvariantCulture), expected - TimeSpan.FromMinutes(1), expected + TimeSpan.FromMinutes(1));

        var me = await browser.GetAsync("/api/v1/me");
        Assert.False(me.Headers.TryGetValues("Set-Cookie", out var reissued) && reissued.Any(c => c.StartsWith("rana_session=", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Last_seen_is_written_only_once_per_interval()
    {
        await _factory.CreateUserAsync("web", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "web", Password);
        var id = (await SessionsOfAsync("web")).Single().Id;

        // 주기 안: 마지막 사용 시각도, 만료도 그대로.
        var recent = DateTime.UtcNow - TimeSpan.FromMinutes(1);
        var expires = DateTime.UtcNow + TimeSpan.FromDays(3);
        await _factory.WithDbAsync(db =>
        {
            var session = db.Sessions.Single(s => s.Id == id);
            session.LastSeenAt = recent;
            session.ExpiresAt = expires;
        });
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
        var untouched = await SessionAsync(id);
        Assert.Equal(recent, untouched.LastSeenAt);
        Assert.Equal(expires, untouched.ExpiresAt);

        // 주기가 지나면: 새로 쓰고, 웹 세션은 만료를 14일 뒤로 민다.
        var old = DateTime.UtcNow - SessionService.TouchInterval - TimeSpan.FromSeconds(1);
        await _factory.WithDbAsync(db => db.Sessions.Single(s => s.Id == id).LastSeenAt = old);
        var before = DateTime.UtcNow;
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
        var touched = await SessionAsync(id);
        Assert.True(touched.LastSeenAt >= before);
        Assert.True(touched.ExpiresAt >= before + SessionService.WebLifetime);
    }

    [Fact]
    public async Task Desktop_session_is_extended_by_refresh_not_by_requests()
    {
        await _factory.CreateUserAsync("desk", Password);
        var desktop = _factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "desk", Password);
        var id = SessionIdOf(tokens.AccessToken);
        var expires = DateTime.UtcNow + TimeSpan.FromDays(3);
        await _factory.WithDbAsync(db =>
        {
            var session = db.Sessions.Single(s => s.Id == id);
            session.LastSeenAt = DateTime.UtcNow - TimeSpan.FromHours(1);
            session.ExpiresAt = expires;
        });

        // 요청은 마지막 사용 시각만 새로 쓴다.
        await desktop.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", tokens.AccessToken));
        Assert.Equal(expires, (await SessionAsync(id)).ExpiresAt);

        // 갱신하면 갱신 토큰의 수명만큼 늘어난다.
        var before = DateTime.UtcNow;
        await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken });
        Assert.True((await SessionAsync(id)).ExpiresAt >= before + TokenService.RefreshTokenLifetime);
    }

    [Fact]
    public async Task Device_list_shows_only_my_sessions_and_marks_this_one()
    {
        await _factory.CreateUserAsync("alice", Password);
        await _factory.CreateUserAsync("bob", Password);
        var browser = _factory.CreateClient();
        browser.DefaultRequestHeaders.UserAgent.ParseAdd("RanaTest/1.0");
        await LoginAsync(browser, "alice", Password);
        await LoginAsync(_factory.CreateClient(), "alice", Password, "desktop", "work laptop");
        await LoginAsync(_factory.CreateClient(), "bob", Password);

        var list = await SessionsAsync(browser);

        Assert.Equal(2, list.Length);
        var mine = Assert.Single(list, s => s.Current);
        Assert.Equal(ClientKind.Web, mine.Client);
        Assert.Equal("RanaTest/1.0", mine.UserAgent);
        var laptop = Assert.Single(list, s => !s.Current);
        Assert.Equal(ClientKind.Desktop, laptop.Client);
        Assert.Equal("work laptop", laptop.ClientName);
    }

    [Fact]
    public async Task Device_list_hides_ended_sessions()
    {
        await _factory.CreateUserAsync("alice", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "alice", Password);
        var old = _factory.CreateClient();
        await LoginAsync(old, "alice", Password);
        await UseCsrfAsync(old);
        await old.PostAsync("/api/v1/auth/logout", null);

        var list = await SessionsAsync(browser);

        Assert.True(Assert.Single(list).Current);
    }

    [Fact]
    public async Task Signing_out_another_of_my_devices()
    {
        await _factory.CreateUserAsync("alice", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "alice", Password);
        await UseCsrfAsync(browser);
        var desktop = _factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "alice", Password);

        var response = await browser.DeleteAsync($"/api/v1/me/sessions/{SessionIdOf(tokens.AccessToken)}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await desktop.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", tokens.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken })).StatusCode);
    }

    [Fact]
    public async Task Someone_elses_session_looks_like_it_does_not_exist()
    {
        await _factory.CreateUserAsync("alice", Password);
        await _factory.CreateUserAsync("bob", Password);
        var alice = _factory.CreateClient();
        await LoginAsync(alice, "alice", Password);
        await UseCsrfAsync(alice);
        var bob = _factory.CreateClient();
        var bobTokens = await LoginTokensAsync(bob, "bob", Password);

        var others = await alice.DeleteAsync($"/api/v1/me/sessions/{SessionIdOf(bobTokens.AccessToken)}");
        var missing = await alice.DeleteAsync($"/api/v1/me/sessions/{Guid.CreateVersion7()}");

        Assert.Equal(HttpStatusCode.NotFound, others.StatusCode);
        Assert.Equal("session_not_found", await ProblemCodeAsync(others));
        Assert.Equal("session_not_found", await ProblemCodeAsync(missing));
        Assert.Equal(HttpStatusCode.OK, (await bob.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", bobTokens.AccessToken))).StatusCode);
    }

    [Fact]
    public async Task Ending_this_session_from_the_list_signs_me_out()
    {
        await _factory.CreateUserAsync("alice", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "alice", Password);
        await UseCsrfAsync(browser);
        var current = (await SessionsAsync(browser)).Single(s => s.Current).Id;

        var response = await browser.DeleteAsync($"/api/v1/me/sessions/{current}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("rana_session=;", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_session_needs_csrf_on_the_web()
    {
        await _factory.CreateUserAsync("alice", Password);
        var browser = _factory.CreateClient();
        await LoginAsync(browser, "alice", Password);
        var tokens = await LoginTokensAsync(_factory.CreateClient(), "alice", Password);

        var response = await browser.DeleteAsync($"/api/v1/me/sessions/{SessionIdOf(tokens.AccessToken)}");

        Assert.Equal("csrf_token_invalid", await ProblemCodeAsync(response));
    }
}
