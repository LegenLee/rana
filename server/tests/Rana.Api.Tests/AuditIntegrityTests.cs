using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Features.Admin;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Auth;
using Rana.Api.Features.Sessions;
using Rana.Core.Entities;
using Rana.Core.Security;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>감사 기록의 원자성과 내용: 바뀐 것과 기록은 함께 남거나 함께 없고, 비밀은 어디에도 남지 않는다.</summary>
public sealed class AuditIntegrityTests
{
    private const string Password = "correct horse battery";
    private const string Users = "/api/v1/admin/users";

    private static async Task<HttpClient> SignedInAsync(RanaApiFactory factory, string username, bool isAdmin = false)
    {
        await factory.CreateUserAsync(username, Password, isAdmin);
        var client = factory.CreateClient();
        (await LoginAsync(client, username, Password)).EnsureSuccessStatusCode();
        await UseCsrfAsync(client);
        return client;
    }

    private static Task<Guid> IdOfAsync(RanaApiFactory factory, string username) =>
        factory.QueryDbAsync(db => db.Users.Single(u => u.NormalizedUsername == username).Id);

    private static RanaApiFactory Failing(string @event) => new(services: With(new FailAuditInterceptor(@event)));

    // ── B. 바꾸는 일이 실패하면 기록도 없다 ──

    [Fact]
    public async Task Refused_changes_leave_no_record()
    {
        using var factory = new RanaApiFactory();
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        var member = await factory.CreateUserAsync("member", Password);
        var before = (await factory.LogsAsync()).Count;

        await admin.PostAsJsonAsync(Users, new { username = "member", password = Password });
        await admin.PatchAsJsonAsync($"{Users}/{await IdOfAsync(factory, "boss")}", new { isAdmin = false });
        await admin.PatchAsJsonAsync($"{Users}/{member.User.Id}", new { email = "not-an-email" });

        Assert.Equal(before, (await factory.LogsAsync()).Count);
    }

    // ── B. 기록이 실패하면 바꾸는 일도 되돌려진다 (경로마다) ──

    [Fact]
    public async Task Creating_a_user_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.UserCreated);

        // 관리자부터 만들 수 없으니 서비스를 바로 불러 확인한다.
        await Assert.ThrowsAsync<DbUpdateException>(() => factory.CreateUserAsync("boss", Password, isAdmin: true));

        Assert.Equal(0, await factory.QueryDbAsync(db => db.Users.Count()));
    }

    [Fact]
    public async Task Updating_a_user_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.UserUpdated);
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        var member = await factory.CreateUserAsync("member", Password);

        var response = await admin.PatchAsJsonAsync($"{Users}/{member.User.Id}", new { name = "Member" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Null(await factory.QueryDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).Name));
    }

    [Fact]
    public async Task Demoting_an_admin_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.UserDemoted);
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        var deputy = await factory.CreateUserAsync("deputy", Password, isAdmin: true);

        var response = await admin.PatchAsJsonAsync($"{Users}/{deputy.User.Id}", new { isAdmin = false });

        // 기록보다 먼저 조건부 UPDATE로 내린 강등도 함께 되돌려진다.
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(await factory.QueryDbAsync(db => db.Users.Single(u => u.Id == deputy.User.Id).IsAdmin));
    }

    [Fact]
    public async Task Deleting_a_user_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.UserDeleted);
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        var member = await SignedInAsync(factory, "member");

        var response = await admin.DeleteAsync($"{Users}/{await IdOfAsync(factory, "member")}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Restoring_a_user_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.UserRestored);
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        var member = await factory.CreateUserAsync("member", Password);
        await admin.DeleteAsync($"{Users}/{member.User.Id}");

        var response = await admin.PostAsync($"{Users}/{member.User.Id}/restore", null);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.NotNull(await factory.QueryDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).DeletedAt));
    }

    [Fact]
    public async Task Issuing_a_one_time_password_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.UserOneTimePasswordIssued);
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        var member = await SignedInAsync(factory, "member");

        var response = await admin.PostAsync($"{Users}/{await IdOfAsync(factory, "member")}/one-time-password", null);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory.CreateClient(), "member", Password)).StatusCode);
    }

    [Fact]
    public async Task Unlocking_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.UserUnlocked);
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        var member = await factory.CreateUserAsync("member", Password);
        await factory.WithDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).LockoutEnd = DateTime.UtcNow + TimeSpan.FromMinutes(5));

        var response = await admin.PostAsync($"{Users}/{member.User.Id}/unlock", null);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.NotNull(await factory.QueryDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).LockoutEnd));
    }

    [Fact]
    public async Task Changing_a_password_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.UserPasswordChanged);
        var member = await SignedInAsync(factory, "member");
        var desktop = await LoginTokensAsync(factory.CreateClient(), "member", Password);

        var response = await member.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = "another long password" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory.CreateClient(), "member", Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", desktop.AccessToken))).StatusCode);
    }

    [Fact]
    public async Task Signing_in_creates_no_session_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.LoginSucceeded);
        await factory.CreateUserAsync("member", Password);

        var response = await LoginAsync(factory.CreateClient(), "member", Password);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, await factory.QueryDbAsync(db => db.Sessions.Count()));
    }

    [Fact]
    public async Task Signing_in_on_a_desktop_leaves_no_session_or_record_when_its_refresh_token_fails()
    {
        using var factory = new RanaApiFactory(services: With(new FailAddingInterceptor<RefreshToken>()));
        await factory.CreateUserAsync("member", Password);

        var response = await LoginAsync(factory.CreateClient(), "member", Password, "desktop");

        // 토큰을 받지 못한 로그인이 기기 목록의 세션이나 로그인 성공 기록으로 남지 않는다.
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, await factory.QueryDbAsync(db => db.Sessions.Count()));
        Assert.Empty(await factory.LogsAsync(AuditEvents.LoginSucceeded));
    }

    [Fact]
    public async Task A_lockout_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.LockedOut);
        var member = await factory.CreateUserAsync("member", Password);
        await factory.WithDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).FailedLoginCount = AuthService.MaxFailedAttempts - 1);

        var response = await LoginAsync(factory.CreateClient(), "member", "wrong password");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Null(await factory.QueryDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).LockoutEnd));
    }

    [Fact]
    public async Task A_lockout_found_while_reserving_an_attempt_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.LockedOut);
        var member = await factory.CreateUserAsync("member", Password);
        // 한도만큼 선점했는데 잠기지 않은 상태 (검증 도중 요청이 끊긴 경우). 다음 시도의 선점이 이를 잠금으로 바꾼다.
        await factory.WithDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).FailedLoginCount = AuthService.MaxFailedAttempts);

        var response = await LoginAsync(factory.CreateClient(), "member", Password);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var user = await factory.QueryDbAsync(db => db.Users.Single(u => u.Id == member.User.Id));
        Assert.Equal(((DateTime?)null, AuthService.MaxFailedAttempts), (user.LockoutEnd, user.FailedLoginCount));
    }

    [Fact]
    public async Task Signing_out_another_device_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.SessionRevoked);
        var browser = await SignedInAsync(factory, "member");
        var desktop = await LoginTokensAsync(factory.CreateClient(), "member", Password);

        var response = await browser.DeleteAsync($"/api/v1/me/sessions/{SessionIdOf(desktop.AccessToken)}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateClient().SendAsync(Bearer(HttpMethod.Get, "/api/v1/me", desktop.AccessToken))).StatusCode);
    }

    [Fact]
    public async Task Ending_all_sessions_after_token_reuse_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.RefreshTokenReused);
        var browser = await SignedInAsync(factory, "member");
        var client = factory.CreateClient();
        var first = await LoginTokensAsync(client, "member", Password);
        await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });
        await factory.WithDbAsync(db => db.RefreshTokens.Single(t => t.ReplacedById != null).RevokedAt =
            DateTime.UtcNow - TokenService.ReplayGracePeriod - TimeSpan.FromSeconds(1));

        var response = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task Purging_is_undone_when_its_record_fails()
    {
        using var factory = Failing(AuditEvents.AuditPurged);
        await factory.WithDbAsync(db => db.AuditLogs.Add(new AuditLog { Event = AuditEvents.LoginFailed, OccurredAt = DateTime.UtcNow - TimeSpan.FromDays(100) }));

        await using var scope = factory.Services.CreateAsyncScope();
        await Assert.ThrowsAsync<DbUpdateException>(() => scope.ServiceProvider.GetRequiredService<AuditService>().PurgeAsync(CancellationToken.None));

        // 지운 흔적 없이 기록이 사라지지 않는다.
        Assert.Single(await factory.LogsAsync(AuditEvents.LoginFailed));
    }

    // ── B. 경합과 재시도 ──

    [Fact]
    public async Task Only_the_winner_of_a_mutual_demotion_is_recorded()
    {
        using var factory = new RanaApiFactory();
        var first = await SignedInAsync(factory, "first", isAdmin: true);
        var second = await SignedInAsync(factory, "second", isAdmin: true);
        var (firstId, secondId) = (await IdOfAsync(factory, "first"), await IdOfAsync(factory, "second"));

        var responses = await Task.WhenAll(
            first.PatchAsJsonAsync($"{Users}/{secondId}", new { isAdmin = false }),
            second.PatchAsJsonAsync($"{Users}/{firstId}", new { isAdmin = false }));

        var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var demotion = Assert.Single(await factory.LogsAsync(AuditEvents.UserDemoted));
        Assert.Equal(winner == responses[0] ? secondId : firstId, demotion.TargetId);
    }

    [Fact]
    public async Task A_retried_serializable_update_is_recorded_once()
    {
        using var factory = new RanaApiFactory(services: With(new SerializationFailureOnceInterceptor(AuditEvents.UserUpdated)));
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        var member = await factory.CreateUserAsync("member", Password);

        var response = await admin.PatchAsJsonAsync($"{Users}/{member.User.Id}", new { name = "Member" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(await factory.LogsAsync(AuditEvents.UserUpdated));
        Assert.Equal("Member", await factory.QueryDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).Name));
    }

    // ── B. 요청이 끊겨도 보안 사건의 기록은 남는다 ──

    private static bool IsReservation(string sql) => sql.Contains("failed_login_count", StringComparison.Ordinal) && sql.Contains("+ 1", StringComparison.Ordinal);

    [Fact]
    public async Task A_failed_sign_in_and_its_lockout_are_recorded_even_if_the_request_is_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        using var factory = new RanaApiFactory(services: With(new CancelOnCommandInterceptor(IsReservation, cancel)));
        var member = await factory.CreateUserAsync("member", Password);
        await factory.WithDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).FailedLoginCount = AuthService.MaxFailedAttempts - 1);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<AuthService>()
                .SignInAsync(new SignInCommand("member", "wrong password", ClientKind.Web, null, null), cancel.Token);
            Assert.Equal("invalid_credentials", result.Error?.Code);
        }

        Assert.True(cancel.IsCancellationRequested);
        Assert.Single(await factory.LogsAsync(AuditEvents.LoginFailed));
        Assert.Single(await factory.LogsAsync(AuditEvents.LockedOut));
    }

    [Fact]
    public async Task Attempts_on_a_locked_account_are_counted_even_if_the_request_is_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        using var factory = new RanaApiFactory(services: With(new CancelOnCommandInterceptor(IsReservation, cancel)));
        var member = await factory.CreateUserAsync("member", Password);
        await factory.WithDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).LockoutEnd = DateTime.UtcNow + TimeSpan.FromMinutes(5));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AuthService>()
                .SignInAsync(new SignInCommand("member", Password, ClientKind.Web, null, null), cancel.Token);
        }

        Assert.Equal(1, Assert.Single(await factory.LogsAsync(AuditEvents.LoginFailedWhileLocked)).Count);
    }

    [Fact]
    public async Task A_lockout_from_a_wrong_current_password_is_recorded_even_if_the_request_is_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        using var factory = new RanaApiFactory(services: With(new CancelOnCommandInterceptor(IsReservation, cancel)));
        var member = await factory.CreateUserAsync("member", Password);
        await factory.WithDbAsync(db => db.Users.Single(u => u.Id == member.User.Id).FailedLoginCount = AuthService.MaxFailedAttempts - 1);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<AuthService>()
                .ChangePasswordAsync(member.User.Id, "wrong password", "another long password", null, cancel.Token);
            Assert.Equal("current_password_invalid", result.Error?.Code);
        }

        Assert.Single(await factory.LogsAsync(AuditEvents.PasswordChangeFailed));
        Assert.Equal("password_change", DetailsOf(Assert.Single(await factory.LogsAsync(AuditEvents.LockedOut))).GetProperty("cause").GetString());
    }

    // ── C. 내용 ──

    [Fact]
    public async Task No_secret_ends_up_in_any_record_or_in_the_audit_api()
    {
        using var factory = new RanaApiFactory();
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        var created = await admin.PostAsJsonAsync(Users, new { username = "member", password = Password, email = "member@example.com" });
        var memberId = (await created.Content.ReadFromJsonAsync<CreateUserResponse>())!.User.Id;

        var browser = factory.CreateClient();
        var cookie = CookieFrom(await LoginAsync(browser, "member", Password), "rana_session").Split('=', 2)[1];
        var csrf = (await browser.GetFromJsonAsync<CsrfResponse>("/api/v1/auth/csrf"))!.Token;
        browser.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf);
        const string changed = "another long password";
        await browser.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = changed });
        var issued = await (await admin.PostAsync($"{Users}/{memberId}/one-time-password", null)).Content.ReadFromJsonAsync<OneTimePasswordResponse>();
        var desktop = factory.CreateClient();
        var tokens = await LoginTokensAsync(desktop, "member", issued!.OneTimePassword);
        var rotated = (await (await desktop.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = tokens.RefreshToken }))
            .Content.ReadFromJsonAsync<LoginResponse>())!.Tokens!;
        await LoginAsync(factory.CreateClient(), "member", "a wrong guess");

        var stored = await factory.QueryDbAsync(db => new
        {
            User = db.Users.Single(u => u.Id == memberId),
            TokenHashes = db.RefreshTokens.Select(t => t.TokenHash).ToList(),
        });
        string[] secrets =
        [
            Password, changed, issued.OneTimePassword, "a wrong guess", tokens.AccessToken, tokens.RefreshToken, rotated.AccessToken, rotated.RefreshToken,
            cookie, csrf, stored.User.PasswordHash!, stored.User.SecurityStamp, SecureTokens.Hash(rotated.RefreshToken), .. stored.TokenHashes,
        ];

        var everything = string.Join('\n', (await factory.LogsAsync()).Select(log =>
            $"{log.Event}|{log.Details}|{log.UserAgent}|{log.IpAddress}|{log.AggregateKey}|{log.TargetType}"));
        var api = await admin.GetStringAsync("/api/v1/admin/audit-logs?limit=200");
        Assert.All(secrets, secret =>
        {
            Assert.DoesNotContain(secret, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, api, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Long_user_agents_are_cut_and_oversized_details_are_refused()
    {
        using var factory = new RanaApiFactory();
        await factory.CreateUserAsync("member", Password);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(new string('a', 600));

        await LoginAsync(client, "member", Password);

        Assert.Equal(AuditWriter.UserAgentMaxLength, Assert.Single(await factory.LogsAsync(AuditEvents.LoginSucceeded)).UserAgent!.Length);
        await using var scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<AuditWriter>();
        Assert.Throws<InvalidOperationException>(() =>
            writer.Add(new AuditEntry(AuditEvents.UserUpdated, Details: new { text = new string('x', AuditWriter.DetailsMaxLength) })));
    }

    [Fact]
    public async Task Records_outlive_the_sessions_and_projects_they_mention()
    {
        using var factory = new RanaApiFactory();
        await factory.CreateUserAsync("member", Password);
        await LoginAsync(factory.CreateClient(), "member", Password);
        var session = Assert.Single(await factory.LogsAsync(AuditEvents.LoginSucceeded)).SessionId;
        await factory.WithDbAsync(db => db.Sessions.Single(s => s.Id == session).RevokedAt = DateTime.UtcNow - SessionService.EndedRetention - TimeSpan.FromDays(1));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SessionService>().PurgeAsync(CancellationToken.None);
        }

        Assert.Equal(0, await factory.QueryDbAsync(db => db.Sessions.Count()));
        Assert.Single(await factory.LogsAsync(AuditEvents.LoginSucceeded));
        // 프로젝트와 세션에는 FK가 없다. 지워진 것을 가리켜도 저장된다.
        await factory.WithDbAsync(db => db.AuditLogs.Add(new AuditLog
        {
            Event = AuditEvents.SessionRevoked,
            OccurredAt = DateTime.UtcNow,
            SessionId = Guid.CreateVersion7(),
            ProjectId = Guid.CreateVersion7(),
        }));
    }

    [Fact]
    public async Task A_user_with_records_cannot_be_hard_deleted()
    {
        using var factory = new RanaApiFactory();
        var admin = await SignedInAsync(factory, "boss", isAdmin: true);
        await admin.PostAsJsonAsync(Users, new { username = "member", password = Password });
        var bossId = await IdOfAsync(factory, "boss");

        await Assert.ThrowsAnyAsync<Exception>(() =>
            factory.QueryDbAsync(db => db.Users.Where(u => u.Id == bossId).ExecuteDelete()));
    }
}
