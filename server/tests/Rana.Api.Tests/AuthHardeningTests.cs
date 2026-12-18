using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Commands;
using Rana.Core.Accounts;
using Rana.Data;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>코드 리뷰에서 나온 실패 시나리오들. 같은 문제가 다시 생기면 여기서 잡는다.</summary>
public sealed class AuthHardeningTests : IDisposable
{
    private const string Password = "correct horse battery";
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<HttpClient> SignedInAdminAsync()
    {
        await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var client = _factory.CreateClient();
        await LoginAsync(client, "boss", Password);
        await UseCsrfAsync(client);
        return client;
    }

    [Fact]
    public async Task Old_device_refreshing_after_password_change_does_not_cut_other_devices()
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        var laptop = await LoginTokensAsync(client, "desk", Password, "desktop");

        var changed = await client.SendAsync(Bearer(HttpMethod.Post, "/api/v1/auth/change-password", laptop.AccessToken,
            new { currentPassword = Password, newPassword = "a brand new password" }));
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        var phone = await LoginTokensAsync(client, "desk", "a brand new password", "app");

        // 노트북이 깨어나 옛 토큰으로 갱신하면 거절만 되고, 휴대폰의 새 세션은 그대로다.
        var stale = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = laptop.RefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        var phoneRefresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = phone.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, phoneRefresh.StatusCode);
    }

    [Fact]
    public async Task Parallel_failures_still_lock_the_account()
    {
        await _factory.CreateUserAsync("target", Password);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => LoginAsync(_factory.CreateClient(), "target", $"wrong guess {i}")));

        await using var scope = _factory.Services.CreateAsyncScope();
        var user = scope.ServiceProvider.GetRequiredService<RanaDbContext>().Users.Single(u => u.NormalizedUsername == "target");
        Assert.NotNull(user.LockoutEnd);
    }

    [Fact]
    public async Task Exhausted_attempts_without_lockout_become_a_lockout()
    {
        // 검증 도중 요청이 끊겨 횟수만 한도에 닿고 잠금은 없는 상태. 맞는 비밀번호로도 검증하지 않고 정식 잠금으로 바꾼다.
        await _factory.CreateUserAsync("stuck", Password);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RanaDbContext>();
            var user = db.Users.Single(u => u.NormalizedUsername == "stuck");
            user.FailedLoginCount = Rana.Api.Features.Auth.AuthService.MaxFailedAttempts;
            await db.SaveChangesAsync();
        }

        var response = await LoginAsync(_factory.CreateClient(), "stuck", Password);

        Assert.Equal("invalid_credentials", await ProblemCodeAsync(response));
        await using var check = _factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<RanaDbContext>().Users.Single(u => u.NormalizedUsername == "stuck");
        Assert.NotNull(after.LockoutEnd);
        Assert.Equal(0, after.FailedLoginCount);
    }

    [Fact]
    public async Task Successful_login_gives_back_the_reserved_attempts()
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        await LoginAsync(client, "desk", "wrong once");

        var ok = await LoginAsync(client, "desk", Password);

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        await using var scope = _factory.Services.CreateAsyncScope();
        Assert.Equal(0, scope.ServiceProvider.GetRequiredService<RanaDbContext>().Users.Single(u => u.NormalizedUsername == "desk").FailedLoginCount);
    }

    [Theory]
    [InlineData("/api/v1/auth/login", "{}")]
    [InlineData("/api/v1/auth/login", "{\"username\":\"a\"}")]
    [InlineData("/api/v1/auth/login", "{\"username\":null,\"password\":\"x\"}")]
    [InlineData("/api/v1/auth/refresh", "{}")]
    public async Task Missing_or_null_fields_are_bad_requests(string url, string body)
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsync(url, new StringContent(body, Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_request", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Creating_a_user_without_username_is_a_bad_request()
    {
        var admin = await SignedInAdminAsync();

        var response = await admin.PostAsync("/api/v1/admin/users", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.Equal("invalid_request", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Profile_fields_are_checked_before_saving()
    {
        var admin = await SignedInAdminAsync();

        var longName = await admin.PostAsJsonAsync("/api/v1/admin/users", new { username = "u1", name = new string('가', 300) });
        Assert.Equal("name_too_long", await ProblemCodeAsync(longName));

        var badLocale = await admin.PostAsJsonAsync("/api/v1/admin/users", new { username = "u2", locale = "this-is-not-a-locale-tag-at-all-xyz" });
        Assert.Equal("locale_invalid", await ProblemCodeAsync(badLocale));

        var badZone = await admin.PostAsJsonAsync("/api/v1/admin/users", new { username = "u3", timeZone = "Mars/Olympus_Mons" });
        Assert.Equal("time_zone_invalid", await ProblemCodeAsync(badZone));

        // 리눅스에서도 찾아지는 Windows 식 이름. 브라우저가 알아듣지 못하므로 IANA 이름만 받는다.
        var windowsZone = await admin.PostAsJsonAsync("/api/v1/admin/users", new { username = "u5", timeZone = "Korea Standard Time" });
        Assert.Equal("time_zone_invalid", await ProblemCodeAsync(windowsZone));

        var good = await admin.PostAsJsonAsync("/api/v1/admin/users", new { username = "u4", name = "후루하타 라나", locale = "ko-KR", timeZone = "Asia/Seoul" });
        Assert.Equal(HttpStatusCode.Created, good.StatusCode);
    }

    /// <summary>NUL이 든 기기 이름은 비밀번호를 보기 전에 거절한다. 맞는 비밀번호에만 400이 나면, 기록을 남기지 않고 비밀번호를 확인하는 길이 된다.</summary>
    [Theory]
    [InlineData("web")]
    [InlineData("desktop")]
    public async Task A_client_name_with_a_nul_character_tells_nothing_about_the_password(string kind)
    {
        await _factory.CreateUserAsync("desk", Password);

        foreach (var password in new[] { Password, "not the password" })
        {
            var response = await LoginAsync(_factory.CreateClient(), "desk", password, kind, clientName: "a\0b");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("invalid_request", await ProblemCodeAsync(response));
        }

        Assert.Equal((0, 0), await _factory.QueryDbAsync(db => (db.Users.Single(u => u.NormalizedUsername == "desk").FailedLoginCount, db.Sessions.Count())));
    }

    [Fact]
    public async Task Overlong_client_name_is_rejected()
    {
        await _factory.CreateUserAsync("desk", Password);

        var response = await LoginAsync(_factory.CreateClient(), "desk", Password, "desktop", clientName: new string('x', 200));

        Assert.Equal("client_name_too_long", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Concurrent_refresh_with_one_token_cannot_fork()
    {
        await _factory.CreateUserAsync("desk", Password);
        var tokens = await LoginTokensAsync(_factory.CreateClient(), "desk", Password);

        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken })));

        Assert.True(results.Count(r => r.StatusCode == HttpStatusCode.OK) <= 1);
    }

    [Fact]
    public async Task Wrong_current_password_counts_toward_lockout()
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        var tokens = await LoginTokensAsync(client, "desk", Password);

        for (var i = 0; i < 5; i++)
        {
            var wrong = await client.SendAsync(Bearer(HttpMethod.Post, "/api/v1/auth/change-password", tokens.AccessToken,
                new { currentPassword = $"guess {i}", newPassword = "attacker password" }));
            Assert.Equal("current_password_invalid", await ProblemCodeAsync(wrong));
        }

        var locked = await client.SendAsync(Bearer(HttpMethod.Post, "/api/v1/auth/change-password", tokens.AccessToken,
            new { currentPassword = Password, newPassword = "attacker password" }));
        Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
        Assert.Equal("account_locked", await ProblemCodeAsync(locked));
    }

    [Fact]
    public async Task One_time_password_cannot_be_kept_by_changing_to_itself()
    {
        var created = await _factory.CreateUserAsync("newbie", password: null);
        var client = _factory.CreateClient();
        var tokens = await LoginTokensAsync(client, "newbie", created.OneTimePassword!);

        var response = await client.SendAsync(Bearer(HttpMethod.Post, "/api/v1/auth/change-password", tokens.AccessToken,
            new { currentPassword = created.OneTimePassword, newPassword = created.OneTimePassword }));

        Assert.Equal("password_unchanged", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Logout_cannot_revoke_someone_elses_refresh_token()
    {
        await _factory.CreateUserAsync("alice", Password);
        await _factory.CreateUserAsync("bob", Password);
        var client = _factory.CreateClient();
        var alice = await LoginTokensAsync(client, "alice", Password);
        var bob = await LoginTokensAsync(client, "bob", Password);

        var logout = await client.SendAsync(Bearer(HttpMethod.Post, "/api/v1/auth/logout", alice.AccessToken, new { refreshToken = bob.RefreshToken }));
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        var bobRefresh = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = bob.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, bobRefresh.StatusCode);
    }

    [Fact]
    public async Task Api_responses_are_not_cached()
    {
        await _factory.CreateUserAsync("desk", Password);

        var response = await LoginAsync(_factory.CreateClient(), "desk", Password, "desktop");

        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task Errors_from_routing_also_carry_a_code()
    {
        // 라우팅이 본문 없이 내던 오류. 클라이언트가 다른 오류처럼 code로 나눌 수 있어야 한다.
        var client = _factory.CreateClient();

        var unknown = await client.GetAsync("/api/v1/no-such-thing");
        var wrongMethod = await client.GetAsync("/api/v1/auth/login");

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("not_found", await ProblemCodeAsync(unknown));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, wrongMethod.StatusCode);
        Assert.Equal("method_not_allowed", await ProblemCodeAsync(wrongMethod));
    }

    [Fact]
    public async Task Unexpected_errors_carry_a_code_but_not_the_exception()
    {
        // 처리하지 못한 예외를 일으킨다: 테이블 이름을 바꾸어 로그인 조회가 실패하게 한다.
        await _factory.CreateUserAsync("desk", Password);
        await _factory.WithDbAsync(db => db.Database.ExecuteSqlRaw("ALTER TABLE users RENAME TO users_gone"));

        var response = await LoginAsync(_factory.CreateClient(), "desk", Password);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("internal_error", await ProblemCodeAsync(response));
        Assert.DoesNotContain("users", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Existing_data_directory_permissions_are_left_alone()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // 운영자가 일부러 그룹 권한을 준 폴더. 서버는 권한을 바꾸지 않고 경고만 남긴다.
        const UnixFileMode groupShared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;
        Directory.CreateDirectory(_factory.DataDirectory, groupShared);
        File.SetUnixFileMode(_factory.DataDirectory, groupShared);

        var response = await _factory.CreateClient().GetAsync("/api/info");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(groupShared, File.GetUnixFileMode(_factory.DataDirectory));
    }

    [Fact]
    public async Task Key_files_are_private()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await _factory.CreateClient().GetAsync("/api/info");

        const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Assert.Equal(privateDirectory, File.GetUnixFileMode(_factory.DataDirectory));
        Assert.Equal(privateDirectory, File.GetUnixFileMode(Path.Combine(_factory.DataDirectory, "keys")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_factory.DataDirectory, "jwt-signing.key")));
    }
}

public sealed class PasswordLengthTests
{
    [Fact]
    public void Length_is_counted_after_nfc_normalization()
    {
        // 4음절 한글. macOS에서 자모가 풀린 채(NFD) 들어오면 UTF-16으로 8칸이 되지만 실제로는 4글자다.
        var decomposed = "가나다라".Normalize(NormalizationForm.FormD);
        Assert.Equal(8, decomposed.Length);

        Assert.Equal(PasswordValidation.TooShort, PasswordPolicy.Validate(decomposed));
    }

    [Fact]
    public void Emoji_count_as_one_character_each()
    {
        Assert.Equal(PasswordValidation.TooShort, PasswordPolicy.Validate("😀😀😀😀abc")); // 7글자 (UTF-16으로는 11칸)
        Assert.Equal(PasswordValidation.Valid, PasswordPolicy.Validate("😀😀😀😀😀😀😀😀")); // 8글자
    }
}

public sealed class CreateAdminArgumentTests
{
    [Theory]
    [InlineData(new[] { "create-admin", "boss" }, true, "boss")]
    [InlineData(new[] { "--environment", "Production", "create-admin", "boss" }, true, "boss")]
    [InlineData(new[] { "create-admin" }, true, null)]
    [InlineData(new[] { "create-admin", "--urls" }, true, null)]
    [InlineData(new string[0], false, null)]
    [InlineData(new[] { "--urls", "http://localhost:5080" }, false, null)]
    public void Finds_the_command_anywhere(string[] args, bool invoked, string? username)
    {
        Assert.Equal(invoked, CreateAdminCommand.IsInvoked(args, out var parsed));
        Assert.Equal(username, parsed);
    }
}
