using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Rana.Api.Features.Admin;
using Rana.Api.Features.Auth;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>관리자의 사용자 관리: 목록과 조회, 수정, 관리자 권한 주고 빼기, 삭제와 복구, 잠금 해제.</summary>
public sealed class UserAdminTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string Users = "/api/v1/admin/users";
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<HttpClient> SignedInAsync(string username, bool isAdmin = false)
    {
        await _factory.CreateUserAsync(username, Password, isAdmin);
        var client = _factory.CreateClient();
        (await LoginAsync(client, username, Password)).EnsureSuccessStatusCode();
        await UseCsrfAsync(client);
        return client;
    }

    private Task<HttpClient> AdminAsync(string username = "boss") => SignedInAsync(username, isAdmin: true);

    private async Task<Guid> CreateAsync(HttpClient admin, object request)
    {
        var response = await admin.PostAsJsonAsync(Users, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreateUserResponse>())!.User.Id;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private Task<int> LivingAdminsAsync() => _factory.QueryDbAsync(db => db.Users.Count(u => u.IsAdmin && u.DeletedAt == null));

    private Task<Guid> IdOfAsync(string username) => _factory.QueryDbAsync(db => db.Users.Single(u => u.NormalizedUsername == username).Id);

    // ── A. 목록과 조회 ──

    [Fact]
    public async Task Admin_sees_profile_and_state_but_no_secrets()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, new { username = "member", password = Password, name = "Member", email = "member@example.com", locale = "ko-KR", timeZone = "Asia/Seoul" });

        using var document = JsonDocument.Parse(await admin.GetStringAsync($"{Users}/{id}"));

        string[] expected = ["id", "username", "name", "email", "locale", "timeZone", "isAdmin", "roles", "mustChangePassword", "lockedUntil", "createdAt", "deletedAt"];
        Assert.Equal(expected.Order(), document.RootElement.EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact]
    public async Task Locked_until_shows_only_while_locked()
    {
        var admin = await AdminAsync();
        var id = (await _factory.CreateUserAsync("member", Password)).User.Id;

        await _factory.WithDbAsync(db => db.Users.Single(u => u.Id == id).LockoutEnd = DateTime.UtcNow + TimeSpan.FromMinutes(10));
        Assert.NotNull((await admin.GetFromJsonAsync<AdminUserResponse>($"{Users}/{id}"))!.LockedUntil);

        await _factory.WithDbAsync(db => db.Users.Single(u => u.Id == id).LockoutEnd = DateTime.UtcNow - TimeSpan.FromMinutes(1));
        Assert.Null((await admin.GetFromJsonAsync<AdminUserResponse>($"{Users}/{id}"))!.LockedUntil);
    }

    [Fact]
    public async Task Deleted_users_are_listed_only_when_asked()
    {
        var admin = await AdminAsync();
        await _factory.CreateUserAsync("stays", Password);
        var gone = (await _factory.CreateUserAsync("gone", Password)).User.Id;
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Users}/{gone}")).StatusCode);

        var living = await admin.GetFromJsonAsync<UserListResponse>(Users);
        var all = await admin.GetFromJsonAsync<UserListResponse>($"{Users}?includeDeleted=true");

        Assert.Equal(["boss", "stays"], living!.Users.Select(u => u.Username));
        Assert.Equal(2, living.Total);
        Assert.Equal(["boss", "gone", "stays"], all!.Users.Select(u => u.Username));
        Assert.NotNull(all.Users.Single(u => u.Username == "gone").DeletedAt);
    }

    [Theory]
    [InlineData("ALI", "alice")]
    [InlineData("example.ORG", "bob")]
    [InlineData("kim", "alice")]
    [InlineData("나무", "carol")]
    public async Task Search_matches_username_name_or_email_ignoring_case(string search, string expected)
    {
        var admin = await AdminAsync();
        await CreateAsync(admin, new { username = "alice", password = Password, name = "Alice Kim" });
        await CreateAsync(admin, new { username = "bob", password = Password, email = "Bob@Example.org" });
        await CreateAsync(admin, new { username = "carol", password = Password, name = "큰나무" });

        var found = await admin.GetFromJsonAsync<UserListResponse>($"{Users}?search={Uri.EscapeDataString(search)}");

        Assert.Equal([expected], found!.Users.Select(u => u.Username));
    }

    [Fact]
    public async Task Pages_are_cut_by_limit_and_offset_in_username_order()
    {
        var admin = await AdminAsync();
        foreach (var name in new[] { "user5", "user2", "user4", "user1", "user3" })
        {
            await _factory.CreateUserAsync(name, Password);
        }

        var page = await admin.GetFromJsonAsync<UserListResponse>($"{Users}?limit=2&offset=2");

        Assert.Equal(["user2", "user3"], page!.Users.Select(u => u.Username));
        Assert.Equal(6, page.Total);
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=201")]
    [InlineData("offset=-1")]
    [InlineData("limit=many")]
    public async Task Out_of_range_paging_is_a_bad_request(string query)
    {
        var admin = await AdminAsync();

        var response = await admin.GetAsync($"{Users}?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_request", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Unknown_user_is_not_found_but_a_deleted_one_still_shows()
    {
        var admin = await AdminAsync();
        var gone = (await _factory.CreateUserAsync("gone", Password)).User.Id;
        await admin.DeleteAsync($"{Users}/{gone}");

        var unknown = await admin.GetAsync($"{Users}/{Guid.CreateVersion7()}");
        var deleted = await admin.GetFromJsonAsync<AdminUserResponse>($"{Users}/{gone}");

        Assert.Equal("user_not_found", await ProblemCodeAsync(unknown));
        Assert.NotNull(deleted!.DeletedAt);
    }

    public static TheoryData<string, string> AdminApis => new()
    {
        { "GET", Users },
        { "GET", $"{Users}/{{id}}" },
        { "PATCH", $"{Users}/{{id}}" },
        { "DELETE", $"{Users}/{{id}}" },
        { "POST", $"{Users}/{{id}}/restore" },
        { "POST", $"{Users}/{{id}}/unlock" },
        { "POST", $"{Users}/{{id}}/one-time-password" },
    };

    [Theory]
    [MemberData(nameof(AdminApis))]
    public async Task Members_are_forbidden_and_strangers_unauthorized(string method, string path)
    {
        var member = await SignedInAsync("member");
        var target = await IdOfAsync("member");
        HttpRequestMessage Request() => new(new HttpMethod(method), path.Replace("{id}", target.ToString()))
        {
            Content = method is "PATCH" ? JsonContent.Create(new { name = "x" }) : null,
        };

        var forbidden = await member.SendAsync(Request());
        var anonymous = await _factory.CreateClient().SendAsync(Request());

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    // ── B. 수정 ──

    [Theory]
    [InlineData("name", 257, "name_too_long")]
    [InlineData("email", "not-an-email", "email_invalid")]
    [InlineData("locale", "korean!", "locale_invalid")]
    [InlineData("timeZone", "Korea Standard Time", "time_zone_invalid")]
    public async Task Updates_follow_the_same_rules_as_creation(string field, object value, string code)
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, new { username = "member", password = Password, name = "Before" });
        var body = new Dictionary<string, object?> { ["name"] = "After", [field] = value is int length ? new string('a', length) : value };

        var response = await admin.PatchAsJsonAsync($"{Users}/{id}", body);

        Assert.Equal(code, await ProblemCodeAsync(response));
        // 하나라도 어긋나면 아무것도 바뀌지 않는다.
        Assert.Equal("Before", (await admin.GetFromJsonAsync<AdminUserResponse>($"{Users}/{id}"))!.Name);
    }

    [Fact]
    public async Task Fields_left_out_stay_and_null_clears()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, new { username = "member", password = Password, name = "Old", email = "member@example.com", locale = "ko", timeZone = "Asia/Seoul" });

        var renamed = await ReadAsync<AdminUserResponse>(await admin.PatchAsJsonAsync($"{Users}/{id}", new { name = "New" }));
        Assert.Equal(("New", "member@example.com", "ko", "Asia/Seoul"), (renamed.Name, renamed.Email, renamed.Locale, renamed.TimeZone));

        var cleared = await ReadAsync<AdminUserResponse>(await admin.PatchAsJsonAsync($"{Users}/{id}", new { email = (string?)null, locale = (string?)null }));
        Assert.Equal(("New", null, null, "Asia/Seoul"), (cleared.Name, cleared.Email, cleared.Locale, cleared.TimeZone));
    }

    [Fact]
    public async Task Email_must_stay_unique_except_for_its_own_case()
    {
        var admin = await AdminAsync();
        await CreateAsync(admin, new { username = "other", password = Password, email = "taken@example.com" });
        var id = await CreateAsync(admin, new { username = "member", password = Password, email = "me@example.com" });

        var taken = await admin.PatchAsJsonAsync($"{Users}/{id}", new { email = "TAKEN@example.com" });
        var recased = await ReadAsync<AdminUserResponse>(await admin.PatchAsJsonAsync($"{Users}/{id}", new { email = "Me@Example.com" }));

        Assert.Equal("email_taken", await ProblemCodeAsync(taken));
        Assert.Equal("Me@Example.com", recased.Email);
    }

    [Fact]
    public async Task Username_cannot_be_changed()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, new { username = "member", password = Password });

        var updated = await ReadAsync<AdminUserResponse>(await admin.PatchAsJsonAsync($"{Users}/{id}", new { username = "renamed", name = "Member" }));

        Assert.Equal("member", updated.Username);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(_factory.CreateClient(), "member", Password)).StatusCode);
    }

    [Fact]
    public async Task Is_admin_cannot_be_null()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, new { username = "member", password = Password });

        var response = await admin.PatchAsJsonAsync($"{Users}/{id}", new { isAdmin = (bool?)null });

        Assert.Equal("invalid_request", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Deleted_users_cannot_be_updated()
    {
        var admin = await AdminAsync();
        var id = (await _factory.CreateUserAsync("gone", Password)).User.Id;
        await admin.DeleteAsync($"{Users}/{id}");

        var response = await admin.PatchAsJsonAsync($"{Users}/{id}", new { name = "Ghost" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("user_not_found", await ProblemCodeAsync(response));
    }

    // ── C. 관리자 권한 주고 빼기 ──

    [Fact]
    public async Task Promotion_works_in_a_session_that_is_already_signed_in()
    {
        var admin = await AdminAsync();
        var member = await SignedInAsync("member");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(Users)).StatusCode);

        await ReadAsync<AdminUserResponse>(await admin.PatchAsJsonAsync($"{Users}/{await IdOfAsync("member")}", new { isAdmin = true }));

        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync(Users)).StatusCode);
    }

    [Fact]
    public async Task Demotion_takes_effect_on_the_next_request()
    {
        var admin = await AdminAsync();
        var other = await AdminAsync("deputy");

        await ReadAsync<AdminUserResponse>(await admin.PatchAsJsonAsync($"{Users}/{await IdOfAsync("deputy")}", new { isAdmin = false }));

        var response = await other.GetAsync(Users);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task The_last_admin_cannot_step_down()
    {
        var admin = await AdminAsync();

        var response = await admin.PatchAsJsonAsync($"{Users}/{await IdOfAsync("boss")}", new { isAdmin = false, name = "Boss" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("last_admin", await ProblemCodeAsync(response));
        Assert.Equal(1, await LivingAdminsAsync());
        // 같은 요청의 다른 변경도 남지 않는다.
        Assert.Null((await admin.GetFromJsonAsync<AdminUserResponse>($"{Users}/{await IdOfAsync("boss")}"))!.Name);
    }

    [Fact]
    public async Task An_admin_may_step_down_while_another_remains()
    {
        var admin = await AdminAsync();
        await AdminAsync("deputy");

        await ReadAsync<AdminUserResponse>(await admin.PatchAsJsonAsync($"{Users}/{await IdOfAsync("boss")}", new { isAdmin = false }));

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Users)).StatusCode);
        Assert.Equal(1, await LivingAdminsAsync());
    }

    [Fact]
    public async Task Two_admins_demoting_each_other_at_once_leave_one()
    {
        var first = await AdminAsync("first");
        var second = await AdminAsync("second");
        var (firstId, secondId) = (await IdOfAsync("first"), await IdOfAsync("second"));

        var responses = await Task.WhenAll(
            first.PatchAsJsonAsync($"{Users}/{secondId}", new { isAdmin = false }),
            second.PatchAsJsonAsync($"{Users}/{firstId}", new { isAdmin = false }));

        // 진 쪽은 이미 관리자가 아니어서 403이거나, 마지막 관리자를 내리려 해 409다.
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.Forbidden);
        Assert.Equal(1, await LivingAdminsAsync());
    }

    // ── D. 삭제와 복구 ──

    [Fact]
    public async Task Deleting_ends_every_session_at_once()
    {
        var admin = await AdminAsync();
        var browser = await SignedInAsync("member");
        var desktop = await LoginTokensAsync(_factory.CreateClient(), "member", Password);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Users}/{await IdOfAsync("member")}")).StatusCode);

        var other = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", desktop.AccessToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = desktop.RefreshToken })).StatusCode);
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(await LoginAsync(other, "member", Password)));
    }

    [Fact]
    public async Task A_deleted_username_stays_reserved_but_the_email_is_freed()
    {
        var admin = await AdminAsync();
        var id = await CreateAsync(admin, new { username = "member", password = Password, email = "shared@example.com" });
        await admin.DeleteAsync($"{Users}/{id}");

        var sameName = await admin.PostAsJsonAsync(Users, new { username = "Member", password = Password });
        var sameEmail = await admin.PostAsJsonAsync(Users, new { username = "newcomer", password = Password, email = "shared@example.com" });

        Assert.Equal("username_taken", await ProblemCodeAsync(sameName));
        Assert.Equal(HttpStatusCode.Created, sameEmail.StatusCode);
        Assert.Null((await admin.GetFromJsonAsync<AdminUserResponse>($"{Users}/{id}"))!.Email);
    }

    [Fact]
    public async Task An_admin_cannot_delete_themselves()
    {
        var admin = await AdminAsync();
        await AdminAsync("deputy");

        var response = await admin.DeleteAsync($"{Users}/{await IdOfAsync("boss")}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("cannot_delete_self", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Two_admins_deleting_each_other_at_once_leave_one()
    {
        var first = await AdminAsync("first");
        var second = await AdminAsync("second");
        var (firstId, secondId) = (await IdOfAsync("first"), await IdOfAsync("second"));

        var responses = await Task.WhenAll(first.DeleteAsync($"{Users}/{secondId}"), second.DeleteAsync($"{Users}/{firstId}"));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Equal(1, await LivingAdminsAsync());
    }

    [Fact]
    public async Task Deleting_twice_is_not_found()
    {
        var admin = await AdminAsync();
        var id = (await _factory.CreateUserAsync("gone", Password)).User.Id;
        await admin.DeleteAsync($"{Users}/{id}");

        var again = await admin.DeleteAsync($"{Users}/{id}");

        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal("user_not_found", await ProblemCodeAsync(again));
    }

    [Fact]
    public async Task Restoring_issues_a_one_time_password_and_revives_nothing_else()
    {
        var admin = await AdminAsync();
        var browser = await SignedInAsync("member");
        var id = await IdOfAsync("member");
        await admin.PatchAsJsonAsync($"{Users}/{id}", new { email = "member@example.com" });
        await admin.DeleteAsync($"{Users}/{id}");
        await _factory.WithDbAsync(db =>
        {
            var user = db.Users.Single(u => u.Id == id);
            user.FailedLoginCount = AuthService.MaxFailedAttempts;
            user.LockoutEnd = DateTime.UtcNow + TimeSpan.FromMinutes(10);
        });

        var restored = await ReadAsync<RestoredUserResponse>(await admin.PostAsync($"{Users}/{id}/restore", null));

        Assert.Null(restored.User.DeletedAt);
        Assert.Null(restored.User.Email);
        Assert.Null(restored.User.LockedUntil);
        Assert.True(restored.User.MustChangePassword);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/me")).StatusCode);
        var fresh = _factory.CreateClient();
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(await LoginAsync(fresh, "member", Password)));
        var login = await ReadAsync<LoginResponse>(await LoginAsync(fresh, "member", restored.OneTimePassword));
        Assert.True(login.User.MustChangePassword);
    }

    [Fact]
    public async Task Only_deleted_users_can_be_restored()
    {
        var admin = await AdminAsync();
        var id = (await _factory.CreateUserAsync("member", Password)).User.Id;

        var living = await admin.PostAsync($"{Users}/{id}/restore", null);
        var unknown = await admin.PostAsync($"{Users}/{Guid.CreateVersion7()}/restore", null);

        Assert.Equal(HttpStatusCode.Conflict, living.StatusCode);
        Assert.Equal("user_not_deleted", await ProblemCodeAsync(living));
        Assert.Equal("user_not_found", await ProblemCodeAsync(unknown));
    }

    // ── F. 잠금 해제 ──

    [Fact]
    public async Task Unlocking_lifts_only_the_lock()
    {
        var admin = await AdminAsync();
        await _factory.CreateUserAsync("member", Password);
        var desktop = await LoginTokensAsync(_factory.CreateClient(), "member", Password);
        var id = await IdOfAsync("member");
        await _factory.WithDbAsync(db =>
        {
            var user = db.Users.Single(u => u.Id == id);
            user.FailedLoginCount = AuthService.MaxFailedAttempts;
            user.LockoutEnd = DateTime.UtcNow + TimeSpan.FromMinutes(10);
        });
        var other = _factory.CreateClient();
        Assert.Equal("invalid_credentials", await ProblemCodeAsync(await LoginAsync(other, "member", Password)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{Users}/{id}/unlock", null)).StatusCode);

        // 비밀번호는 그대로라 바로 로그인되고, 이미 있던 세션도 그대로다.
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(other, "member", Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", desktop.AccessToken))).StatusCode);
        Assert.Null((await admin.GetFromJsonAsync<AdminUserResponse>($"{Users}/{id}"))!.LockedUntil);
    }

    [Fact]
    public async Task Unlocking_needs_a_living_user()
    {
        var admin = await AdminAsync();
        var gone = (await _factory.CreateUserAsync("gone", Password)).User.Id;
        await admin.DeleteAsync($"{Users}/{gone}");

        Assert.Equal("user_not_found", await ProblemCodeAsync(await admin.PostAsync($"{Users}/{gone}/unlock", null)));
        Assert.Equal("user_not_found", await ProblemCodeAsync(await admin.PostAsync($"{Users}/{Guid.CreateVersion7()}/unlock", null)));
    }
}
