using System.Net;
using System.Net.Http.Json;
using Rana.Api.Features.Admin;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Features.Auth;
using Rana.Data;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

public sealed class AuthApiTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Web_login_me_and_logout()
    {
        await _factory.CreateUserAsync("LegenLee", Password);
        var client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode);

        // 대소문자가 달라도 같은 아이디다.
        var login = await LoginAsync(client, "legenlee", Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var body = await login.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.Null(body!.Tokens);
        Assert.Equal("LegenLee", body.User.Username);

        var me = await client.GetFromJsonAsync<UserResponse>("/api/v1/me");
        Assert.Equal("LegenLee", me!.Username);

        await UseCsrfAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Five_failures_lock_the_account()
    {
        await _factory.CreateUserAsync("furuhata", Password);
        var client = _factory.CreateClient();

        for (var i = 0; i < AuthService.MaxFailedAttempts; i++)
        {
            var failed = await LoginAsync(client, "furuhata", "wrong password");
            Assert.Equal("invalid_credentials", await ProblemCodeAsync(failed));
        }

        // 잠긴 동안에는 맞는 비밀번호도 들어가지 못하고, 틀린 비밀번호와 같은 응답을 받는다.
        // 다르게 답하면 잠긴 동안에도 비밀번호를 시험할 수 있고, 아이디가 있는지도 드러난다.
        var locked = await LoginAsync(client, "furuhata", Password);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(locked));
    }

    [Fact]
    public async Task Unknown_user_gets_the_same_error_as_wrong_password()
    {
        var client = _factory.CreateClient();

        var response = await LoginAsync(client, "nobody", Password);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task One_time_password_must_be_changed()
    {
        var admin = await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var adminClient = _factory.CreateClient();
        await LoginAsync(adminClient, "boss", Password);
        await UseCsrfAsync(adminClient);

        // 비밀번호 없이 만들면 일회용 비밀번호가 응답에 한 번 실린다.
        var created = await adminClient.PostAsJsonAsync("/api/v1/admin/users", new { username = "newbie" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = await created.Content.ReadFromJsonAsync<CreateUserResponse>();
        var oneTimePassword = createdBody!.OneTimePassword!;
        Assert.Equal(16, oneTimePassword.Length);
        Assert.True(createdBody.User.MustChangePassword);

        var user = _factory.CreateClient();
        var login = await LoginAsync(user, "newbie", oneTimePassword);
        Assert.True((await login.Content.ReadFromJsonAsync<LoginResponse>())!.User.MustChangePassword);

        await UseCsrfAsync(user);
        var weak = await user.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = oneTimePassword, newPassword = "short" });
        Assert.Equal("password_too_short", await ProblemCodeAsync(weak));

        var changed = await user.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = oneTimePassword, newPassword = "brand new password" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        // 웹은 새 쿠키를 받아 그대로 쓴다.
        var me = await user.GetFromJsonAsync<UserResponse>("/api/v1/me");
        Assert.False(me!.MustChangePassword);

        var fresh = _factory.CreateClient();
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(await LoginAsync(fresh, "newbie", oneTimePassword)));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(fresh, "newbie", "brand new password")).StatusCode);
    }

    [Fact]
    public async Task Admin_with_one_time_password_must_change_it_before_admin_work()
    {
        var created = await _factory.CreateUserAsync("firstadmin", password: null, isAdmin: true);
        var client = _factory.CreateClient();
        await LoginAsync(client, "firstadmin", created.OneTimePassword!);
        await UseCsrfAsync(client);

        var blocked = await client.PostAsJsonAsync("/api/v1/admin/users", new { username = "someone" });

        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("password_change_required", await ProblemCodeAsync(blocked));
    }

    [Fact]
    public async Task Non_admin_cannot_manage_users()
    {
        await _factory.CreateUserAsync("member", Password);
        var client = _factory.CreateClient();
        await LoginAsync(client, "member", Password);
        await UseCsrfAsync(client);

        var response = await client.PostAsJsonAsync("/api/v1/admin/users", new { username = "someone" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Cookie_requests_that_change_state_need_csrf_token()
    {
        await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var client = _factory.CreateClient();
        await LoginAsync(client, "boss", Password);

        var withoutToken = await client.PostAsJsonAsync("/api/v1/admin/users", new { username = "someone" });
        Assert.Equal(HttpStatusCode.BadRequest, withoutToken.StatusCode);
        Assert.Equal("csrf_token_invalid", await ProblemCodeAsync(withoutToken));

        await UseCsrfAsync(client);
        var withToken = await client.PostAsJsonAsync("/api/v1/admin/users", new { username = "someone" });
        Assert.Equal(HttpStatusCode.Created, withToken.StatusCode);
    }

    [Fact]
    public async Task Username_rules_apply_through_the_api()
    {
        await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var client = _factory.CreateClient();
        await LoginAsync(client, "boss", Password);
        await UseCsrfAsync(client);

        var reserved = await client.PostAsJsonAsync("/api/v1/admin/users", new { username = "Admin" });
        Assert.Equal("username_reserved", await ProblemCodeAsync(reserved));

        var duplicate = await client.PostAsJsonAsync("/api/v1/admin/users", new { username = "BOSS" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("username_taken", await ProblemCodeAsync(duplicate));
    }

    [Fact]
    public async Task Desktop_tokens_rotate_and_a_quick_retry_is_only_rejected()
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();

        var login = await LoginAsync(client, "desk", Password, kind: "desktop");
        var first = (await login.Content.ReadFromJsonAsync<LoginResponse>())!.Tokens!;
        Assert.Equal(900, first.ExpiresIn);

        var me = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", first.AccessToken));
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        var refreshed = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });
        var second = (await refreshed.Content.ReadFromJsonAsync<LoginResponse>())!.Tokens!;
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);

        // 교체된 지 30초 안에 옛 토큰이 다시 오면 응답을 잃은 정상 재시도로 보고 거절만 한다. 새 토큰은 그대로 쓴다.
        var retried = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });
        Assert.Equal("refresh_token_invalid", await ProblemCodeAsync(retried));
        var stillValid = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = second.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, stillValid.StatusCode);
    }

    [Fact]
    public async Task Late_reuse_of_a_replaced_token_ends_every_session()
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        var first = await LoginTokensAsync(client, "desk", Password);
        var second = (await (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken }))
            .Content.ReadFromJsonAsync<LoginResponse>())!.Tokens!;
        var web = _factory.CreateClient();
        await LoginAsync(web, "desk", Password);

        // 30초가 지난 것처럼 교체 시각을 앞당긴다.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RanaDbContext>();
            var replaced = db.RefreshTokens.Single(t => t.ReplacedById != null);
            replaced.RevokedAt = DateTime.UtcNow - TokenService.ReplayGracePeriod - TimeSpan.FromSeconds(1);
            await db.SaveChangesAsync();
        }

        // 늦게 다시 온 옛 토큰은 도난으로 본다. 갱신 토큰, 액세스 토큰, 웹 세션이 모두 끝난다.
        var reused = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });
        Assert.Equal("refresh_token_invalid", await ProblemCodeAsync(reused));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = second.RefreshToken })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", second.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.GetAsync("/api/v1/me")).StatusCode);

        // 경보는 한 번만 울린다. 다시 로그인한 뒤 같은 옛 토큰을 또 보내도 새 세션은 살아 있다.
        var fresh = await LoginTokensAsync(client, "desk", Password);
        var again = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", fresh.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = fresh.RefreshToken })).StatusCode);
    }

    [Fact]
    public async Task Expired_replaced_token_cannot_end_sessions()
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        var first = await LoginTokensAsync(client, "desk", Password);
        var second = (await (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken }))
            .Content.ReadFromJsonAsync<LoginResponse>())!.Tokens!;

        // 몇 달 전의 교체된 토큰을 흉내 낸다: 이미 만료되었고, 교체된 지도 오래되었다.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RanaDbContext>();
            var replaced = db.RefreshTokens.Single(t => t.ReplacedById != null);
            replaced.RevokedAt = DateTime.UtcNow - TimeSpan.FromDays(60);
            replaced.ExpiresAt = DateTime.UtcNow - TimeSpan.FromDays(30);
            await db.SaveChangesAsync();
        }

        var replayed = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });

        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", second.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = second.RefreshToken })).StatusCode);
    }

    [Fact]
    public async Task Refresh_token_from_an_older_session_is_refused()
    {
        // 전체 폐기와 갱신이 겹쳐 폐기를 피한 토큰을 흉내 낸다: 폐기하지 않고 사용자의 securityStamp만 바꾼다.
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        var tokens = await LoginTokensAsync(client, "desk", Password);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RanaDbContext>();
            db.Users.Single(u => u.NormalizedUsername == "desk").SecurityStamp = Guid.NewGuid().ToString("N");
            await db.SaveChangesAsync();
        }

        var response = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Changing_password_cuts_existing_access_tokens()
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        var tokens = (await (await LoginAsync(client, "desk", Password, kind: "app")).Content.ReadFromJsonAsync<LoginResponse>())!.Tokens!;

        // Bearer 요청은 CSRF 토큰이 필요 없다.
        var changed = await client.SendAsync(Bearer(HttpMethod.Post, "/api/v1/auth/change-password", tokens.AccessToken,
            new { currentPassword = Password, newPassword = "another long password" }));
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        var me = await client.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", tokens.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }
}
