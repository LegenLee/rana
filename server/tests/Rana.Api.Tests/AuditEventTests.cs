using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Commands;
using Rana.Api.Features.Admin;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Auth;
using Rana.Api.Localization;
using Rana.Core.Entities;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>감사 기록: 사건마다 누가, 무엇을, 어디서, 어느 세션에서 했는지 맞게 남는다.</summary>
public sealed class AuditEventTests : IDisposable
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

    private Task<Guid> IdOfAsync(string username) => _factory.QueryDbAsync(db => db.Users.Single(u => u.NormalizedUsername == username).Id);

    private Task<Guid> SessionOfAsync(string username) => _factory.QueryDbAsync(db =>
        db.Sessions.Where(s => s.UserId == db.Users.Single(u => u.NormalizedUsername == username).Id && s.RevokedAt == null)
            .OrderBy(s => s.CreatedAt).Select(s => s.Id).First());

    private async Task<AuditLog> SingleAsync(string @event) => Assert.Single(await _factory.LogsAsync(@event));

    /// <summary>테스트 준비(CreateUserAsync)로 만든 계정도 user.created와 user.promoted를 남기므로, 대상으로 거른다.</summary>
    private async Task<List<AuditLog>> AboutAsync(string @event, Guid target) =>
        [.. (await _factory.LogsAsync(@event)).Where(log => log.TargetId == target)];

    [Fact]
    public void Every_event_has_a_name_on_screen()
    {
        var catalog = _factory.Services.GetRequiredService<MessageCatalog>();

        Assert.All(AuditEvents.All.Keys, key =>
        {
            Assert.NotEqual($"audit.{key}", catalog.Get("ko", $"audit.{key}"));
            Assert.NotEqual($"audit.{key}", catalog.Get("en", $"audit.{key}"));
        });
    }

    [Fact]
    public async Task Admin_actions_name_the_admin_the_target_and_the_web_session()
    {
        var admin = await SignedInAsync("boss", isAdmin: true);
        var (bossId, bossSession) = (await IdOfAsync("boss"), await SessionOfAsync("boss"));

        var created = await admin.PostAsJsonAsync(Users, new { username = "member", password = Password, email = "member@example.com" });
        var memberId = (await created.Content.ReadFromJsonAsync<CreateUserResponse>())!.User.Id;

        var log = Assert.Single(await AboutAsync(AuditEvents.UserCreated, memberId));
        Assert.Equal((AuditActorKind.User, bossId, AuditVia.Web, bossSession), (log.ActorKind, log.ActorId, log.Via, log.SessionId));
        Assert.Equal(AuditTargets.User, log.TargetType);
        Assert.Equal("member", DetailsOf(log).GetProperty("username").GetString());
        Assert.Empty(await AboutAsync(AuditEvents.UserPromoted, memberId));
    }

    [Fact]
    public async Task A_desktop_token_is_recorded_as_desktop_with_its_session()
    {
        await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var tokens = await LoginTokensAsync(_factory.CreateClient(), "boss", Password);

        var created = await _factory.CreateClient().SendAsync(Bearer(HttpMethod.Post, Users, tokens.AccessToken, new { username = "member", password = Password }));
        var memberId = (await created.Content.ReadFromJsonAsync<CreateUserResponse>())!.User.Id;

        var log = Assert.Single(await AboutAsync(AuditEvents.UserCreated, memberId));
        Assert.Equal((AuditVia.Desktop, SessionIdOf(tokens.AccessToken)), (log.Via, log.SessionId));
    }

    [Fact]
    public async Task Every_path_that_grants_admin_rights_records_a_promotion()
    {
        var admin = await SignedInAsync("boss", isAdmin: true);

        await admin.PostAsJsonAsync(Users, new { username = "second", password = Password, isAdmin = true });
        var third = await _factory.CreateUserAsync("third", Password);
        await admin.PatchAsJsonAsync($"{Users}/{third.User.Id}", new { isAdmin = true });
        await admin.DeleteAsync($"{Users}/{third.User.Id}");
        await admin.PostAsync($"{Users}/{third.User.Id}/restore", null);

        var bossId = await IdOfAsync("boss");
        var promotions = (await _factory.LogsAsync(AuditEvents.UserPromoted)).Where(p => p.TargetId != bossId);
        Assert.Equal(["created", "promoted", "restored"], promotions.Select(p => DetailsOf(p).GetProperty("cause").GetString()));
        // 지울 때 관리자 접근을 잃은 것도 user.demoted로 남는다.
        var demotion = await SingleAsync(AuditEvents.UserDemoted);
        Assert.Equal(("deleted", third.User.Id), (DetailsOf(demotion).GetProperty("cause").GetString(), demotion.TargetId));
    }

    [Fact]
    public async Task Create_admin_is_recorded_as_a_server_command()
    {
        Assert.Equal(0, await CreateAdminCommand.RunAsync(_factory.Services, "boss"));

        var created = await SingleAsync(AuditEvents.UserCreated);
        var promoted = await SingleAsync(AuditEvents.UserPromoted);
        Assert.All([created, promoted], log => Assert.Equal((AuditActorKind.ServerCommand, (Guid?)null, AuditVia.Cli), (log.ActorKind, log.ActorId, log.Via)));
    }

    [Fact]
    public async Task Updates_record_only_allowed_fields_that_changed()
    {
        var admin = await SignedInAsync("boss", isAdmin: true);
        var member = await _factory.CreateUserAsync("member", Password);

        await admin.PatchAsJsonAsync($"{Users}/{member.User.Id}", new { name = "Member", email = "member@example.com", locale = (string?)null });
        await admin.PatchAsJsonAsync($"{Users}/{member.User.Id}", new { name = "Member" });

        var update = await SingleAsync(AuditEvents.UserUpdated);
        var changes = DetailsOf(update).GetProperty("changes");
        Assert.Equal(["email", "name"], changes.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(("Member", "member@example.com"), (changes.GetProperty("name").GetProperty("after").GetString(), changes.GetProperty("email").GetProperty("after").GetString()));
    }

    [Fact]
    public async Task Editing_your_own_profile_is_recorded_with_you_as_both_actor_and_target()
    {
        var client = await SignedInAsync("member");
        var memberId = await IdOfAsync("member");

        await client.PatchAsJsonAsync("/api/v1/me", new { email = "me@example.com" });

        var log = await SingleAsync(AuditEvents.UserUpdated);
        Assert.Equal((memberId, memberId), (log.ActorId, log.TargetId));
    }

    [Fact]
    public async Task Deleting_records_the_email_that_was_cleared_and_the_sessions_that_ended()
    {
        var admin = await SignedInAsync("boss", isAdmin: true);
        var created = await admin.PostAsJsonAsync(Users, new { username = "member", password = Password, email = "member@example.com" });
        var memberId = (await created.Content.ReadFromJsonAsync<CreateUserResponse>())!.User.Id;
        await LoginAsync(_factory.CreateClient(), "member", Password);

        await admin.DeleteAsync($"{Users}/{memberId}");

        var details = DetailsOf(await SingleAsync(AuditEvents.UserDeleted));
        Assert.Equal(("member@example.com", 1), (details.GetProperty("email").GetString(), details.GetProperty("endedSessions").GetInt32()));
        Assert.Empty(await _factory.LogsAsync(AuditEvents.UserDemoted));
    }

    [Fact]
    public async Task One_time_password_issue_unlock_and_password_change_are_recorded()
    {
        var admin = await SignedInAsync("boss", isAdmin: true);
        var member = await SignedInAsync("member");
        var memberId = await IdOfAsync("member");

        // 잠겨 있지 않은 사람의 잠금 해제는 바뀌는 것이 없어 기록하지 않는다.
        await admin.PostAsync($"{Users}/{memberId}/unlock", null);
        Assert.Empty(await _factory.LogsAsync(AuditEvents.UserUnlocked));
        await _factory.WithDbAsync(db => db.Users.Single(u => u.Id == memberId).LockoutEnd = DateTime.UtcNow + TimeSpan.FromMinutes(5));
        await admin.PostAsync($"{Users}/{memberId}/unlock", null);
        Assert.NotNull(await SingleAsync(AuditEvents.UserUnlocked));

        await member.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = "another long password" });
        var change = await SingleAsync(AuditEvents.UserPasswordChanged);
        Assert.Equal((memberId, await SessionOfAsync("member")), (change.ActorId, change.SessionId));

        await admin.PostAsync($"{Users}/{memberId}/one-time-password", null);
        Assert.Equal(1, DetailsOf(await SingleAsync(AuditEvents.UserOneTimePasswordIssued)).GetProperty("endedSessions").GetInt32());
    }

    [Fact]
    public async Task A_successful_sign_in_names_the_new_session_and_the_device()
    {
        await _factory.CreateUserAsync("desk", Password);

        var tokens = await LoginTokensAsync(_factory.CreateClient(), "desk", Password);

        var log = await SingleAsync(AuditEvents.LoginSucceeded);
        Assert.Equal((AuditActorKind.User, await IdOfAsync("desk"), AuditVia.Desktop, SessionIdOf(tokens.AccessToken)), (log.ActorKind, log.ActorId, log.Via, log.SessionId));
    }

    [Fact]
    public async Task A_wrong_password_is_recorded_against_the_account_by_an_anonymous_actor()
    {
        await _factory.CreateUserAsync("member", Password);

        await LoginAsync(_factory.CreateClient(), "member", "wrong password");

        var log = await SingleAsync(AuditEvents.LoginFailed);
        Assert.Equal((AuditActorKind.Anonymous, (Guid?)null, await IdOfAsync("member")), (log.ActorKind, log.ActorId, log.TargetId));
    }

    [Fact]
    public async Task A_failure_from_a_signed_in_browser_names_whoever_is_signed_in_there()
    {
        // 2026-12-08 "A가 로그인한 채로 B의 비밀번호를 시험함"도 남게, 하나씩 남기는 기록은 그 브라우저의 사람으로 정함.
        var browser = await SignedInAsync("alice");
        await _factory.CreateUserAsync("bob", Password);
        var (aliceId, aliceSession) = (await IdOfAsync("alice"), await SessionOfAsync("alice"));

        await LoginAsync(browser, "bob", "wrong password");
        await LoginAsync(browser, "nobody", Password);

        var failure = await SingleAsync(AuditEvents.LoginFailed);
        Assert.Equal((AuditActorKind.User, aliceId, AuditVia.Web, aliceSession, await IdOfAsync("bob")), (failure.ActorKind, failure.ActorId, failure.Via, failure.SessionId, failure.TargetId));
        // 여러 사람의 시도를 모으는 집계 행은 익명이다.
        Assert.Equal((AuditActorKind.Anonymous, (Guid?)null), (await SingleAsync(AuditEvents.LoginFailedUnknownUser) is var row ? (row.ActorKind, row.ActorId) : default));
    }

    [Fact]
    public async Task Counting_inside_a_transaction_is_refused()
    {
        // 유니크 위반 뒤 다시 올리는 방식이 PostgreSQL에서는 트랜잭션 안에서 실패하므로 막는다.
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Rana.Data.RanaDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<AuditWriter>().CountAsync(AuditEvents.LoginFailedUnknownUser));
    }

    [Theory]
    [InlineData("::ffff:192.0.2.7", "192.0.2.7")]
    [InlineData("192.0.2.7", "192.0.2.7")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    public void An_ipv4_address_inside_ipv6_is_written_as_ipv4(string address, string expected)
    {
        Assert.Equal(expected, AuditWriter.FormatIp(System.Net.IPAddress.Parse(address)));
        Assert.Null(AuditWriter.FormatIp(null));
    }

    [Fact]
    public async Task Unknown_usernames_add_up_in_one_row_without_the_typed_name()
    {
        // 테스트 서버의 연결에는 IP가 없다. 집계 키에 NULL이 들어가면 시도마다 새 행이 생긴다.
        var client = _factory.CreateClient();
        for (var i = 0; i < 3; i++)
        {
            await LoginAsync(client, "secret-typed-in-the-wrong-field", Password);
        }

        // 세 시도가 정각을 사이에 두면 1시간 구간이 둘로 나뉜다. 그래도 행은 시도보다 적고 횟수의 합은 같다.
        var rows = await _factory.LogsAsync(AuditEvents.LoginFailedUnknownUser);
        Assert.InRange(rows.Count, 1, 2);
        Assert.Equal(3, rows.Sum(r => r.Count));
        Assert.All(rows, row => Assert.Equal(((Guid?)null, (string?)null), (row.TargetId, row.Details)));
        Assert.All(rows, row => Assert.NotNull(row.LastOccurredAt));
        Assert.DoesNotContain(await _factory.LogsAsync(), log => $"{log.Details}{log.AggregateKey}".Contains("secret-typed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Attempts_on_a_locked_account_add_up_per_account_without_new_failure_rows()
    {
        await _factory.CreateUserAsync("member", Password);
        var memberId = await IdOfAsync("member");
        await _factory.WithDbAsync(db => db.Users.Single(u => u.Id == memberId).LockoutEnd = DateTime.UtcNow + TimeSpan.FromMinutes(10));

        var client = _factory.CreateClient();
        for (var i = 0; i < 3; i++)
        {
            await LoginAsync(client, "member", Password);
        }

        // 정각을 사이에 두면 구간이 둘로 나뉠 수 있다 (Unknown_usernames_add_up... 참고).
        var rows = await _factory.LogsAsync(AuditEvents.LoginFailedWhileLocked);
        Assert.InRange(rows.Count, 1, 2);
        Assert.Equal(3, rows.Sum(r => r.Count));
        Assert.All(rows, row => Assert.Equal(memberId, row.TargetId));
        Assert.Empty(await _factory.LogsAsync(AuditEvents.LoginFailed));
    }

    [Fact]
    public async Task A_lockout_is_recorded_once_with_its_cause()
    {
        await _factory.CreateUserAsync("member", Password);
        var client = _factory.CreateClient();

        for (var i = 0; i < AuthService.MaxFailedAttempts + 2; i++)
        {
            await LoginAsync(client, "member", "wrong password");
        }

        var lockout = await SingleAsync(AuditEvents.LockedOut);
        Assert.Equal("login", DetailsOf(lockout).GetProperty("cause").GetString());
        Assert.Equal(AuthService.MaxFailedAttempts, (await _factory.LogsAsync(AuditEvents.LoginFailed)).Count);
    }

    [Fact]
    public async Task A_lockout_found_by_the_self_healing_path_is_recorded_once()
    {
        await _factory.CreateUserAsync("member", Password);
        var memberId = await IdOfAsync("member");
        // 한도만큼 선점했는데 잠그기 전에 요청이 끊긴 상태
        await _factory.WithDbAsync(db => db.Users.Single(u => u.Id == memberId).FailedLoginCount = AuthService.MaxFailedAttempts);

        await LoginAsync(_factory.CreateClient(), "member", Password);
        await LoginAsync(_factory.CreateClient(), "member", Password);

        Assert.Equal("login", DetailsOf(await SingleAsync(AuditEvents.LockedOut)).GetProperty("cause").GetString());
    }

    [Fact]
    public async Task A_wrong_current_password_is_recorded_with_the_session_and_can_lock()
    {
        var client = await SignedInAsync("member");
        var session = await SessionOfAsync("member");

        for (var i = 0; i < AuthService.MaxFailedAttempts; i++)
        {
            await client.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = "wrong password", newPassword = "another long password" });
        }

        var failures = await _factory.LogsAsync(AuditEvents.PasswordChangeFailed);
        Assert.Equal(AuthService.MaxFailedAttempts, failures.Count);
        Assert.All(failures, f => Assert.Equal(session, f.SessionId));
        var lockout = await SingleAsync(AuditEvents.LockedOut);
        Assert.Equal(("password_change", session), (DetailsOf(lockout).GetProperty("cause").GetString(), lockout.SessionId));
    }

    [Fact]
    public async Task Refresh_token_reuse_names_the_session_of_the_replayed_token_not_the_token()
    {
        await _factory.CreateUserAsync("desk", Password);
        var client = _factory.CreateClient();
        var first = await LoginTokensAsync(client, "desk", Password);
        await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });
        await _factory.WithDbAsync(db => db.RefreshTokens.Single(t => t.ReplacedById != null).RevokedAt =
            DateTime.UtcNow - TokenService.ReplayGracePeriod - TimeSpan.FromSeconds(1));

        await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = first.RefreshToken });

        var log = await SingleAsync(AuditEvents.RefreshTokenReused);
        var details = DetailsOf(log);
        Assert.Equal((AuditActorKind.Anonymous, await IdOfAsync("desk")), (log.ActorKind, log.TargetId));
        Assert.Equal(SessionIdOf(first.AccessToken), details.GetProperty("replayedSessionId").GetGuid());
        Assert.Equal(1, details.GetProperty("endedSessions").GetInt32());
    }

    [Fact]
    public async Task Signing_out_another_device_is_recorded_but_signing_yourself_out_is_not()
    {
        var browser = await SignedInAsync("member");
        var desktop = await LoginTokensAsync(_factory.CreateClient(), "member", Password);
        var current = await SessionOfAsync("member");

        await browser.DeleteAsync($"/api/v1/me/sessions/{SessionIdOf(desktop.AccessToken)}");
        await browser.DeleteAsync($"/api/v1/me/sessions/{current}");

        var log = await SingleAsync(AuditEvents.SessionRevoked);
        Assert.Equal((AuditTargets.Session, SessionIdOf(desktop.AccessToken), current), (log.TargetType, log.TargetId, log.SessionId));

        var other = await SignedInAsync("other");
        Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsync("/api/v1/auth/logout", null)).StatusCode);
        Assert.Single(await _factory.LogsAsync(AuditEvents.SessionRevoked));
    }
}
