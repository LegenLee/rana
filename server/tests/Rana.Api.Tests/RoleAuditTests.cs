using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Commands;
using Rana.Api.Features.Admin;
using Rana.Api.Features.Audit;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.PermissionTestKit;

namespace Rana.Api.Tests;

/// <summary>
/// 역할과 배정의 감사 기록. 권한이 생기거나 없어지는 경로마다 기록이 남고, 바꾸는 일과 기록은 함께 남거나 함께 없다.
/// </summary>
public sealed class RoleAuditTests
{
    private static readonly string Create = SystemActions.ProjectCreate.Key;
    private static readonly string Chat = SystemActions.ChatCreateGroup.Key;
    private const string Users = "/api/v1/admin/users";

    /// <summary>관리자는 역할 없이 만든다. 준비 단계의 role.assigned가 시험할 기록에 섞이거나 주입한 실패에 걸리지 않게.</summary>
    private static Task<HttpClient> AdminAsync(RanaApiFactory factory) => factory.SignedInAsync("boss", isAdmin: true, roleIds: []);

    private static async Task<List<AuditLog>> AboutAsync(RanaApiFactory factory, string @event, Guid target) =>
        [.. (await factory.LogsAsync(@event)).Where(log => log.TargetId == target)];

    private static void AssertRole(AuditLog log, Guid roleId, string roleName, string cause)
    {
        var details = DetailsOf(log);
        Assert.Equal((roleId, roleName, cause), (details.GetProperty("roleId").GetGuid(), details.GetProperty("roleName").GetString(), details.GetProperty("cause").GetString()));
    }

    // ── 사건 ──

    [Fact]
    public async Task Role_changes_name_the_admin_and_the_role()
    {
        using var factory = new RanaApiFactory();
        var admin = await AdminAsync(factory);
        var bossId = await factory.IdOfAsync("boss");

        var role = await admin.CreateRoleAsync("writers", Create, Chat);
        (await admin.PatchAsJsonAsync($"{Roles}/{role.Id}", new { version = role.Version, name = "authors", description = "새 설명", actions = new[] { Chat } })).EnsureSuccessStatusCode();
        (await admin.PostAsync($"{Roles}/{role.Id}/default", null)).EnsureSuccessStatusCode();

        var created = Assert.Single(await AboutAsync(factory, AuditEvents.RoleCreated, role.Id));
        Assert.Equal((AuditActorKind.User, bossId, AuditTargets.Role), (created.ActorKind, created.ActorId, created.TargetType));
        Assert.Equal([Create, Chat], DetailsOf(created).GetProperty("actions").EnumerateArray().Select(a => a.GetString()));

        var updated = DetailsOf(Assert.Single(await AboutAsync(factory, AuditEvents.RoleUpdated, role.Id)));
        var changes = updated.GetProperty("changes");
        Assert.Equal(("writers", "authors"), (changes.GetProperty("name").GetProperty("before").GetString(), changes.GetProperty("name").GetProperty("after").GetString()));
        Assert.Equal([Create, Chat], changes.GetProperty("actions").GetProperty("before").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal([Chat], changes.GetProperty("actions").GetProperty("after").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal((null, "새 설명"), (changes.GetProperty("description").GetProperty("before").GetString(), changes.GetProperty("description").GetProperty("after").GetString()));

        var setDefault = DetailsOf(Assert.Single(await AboutAsync(factory, AuditEvents.RoleMadeDefault, role.Id)));
        Assert.Equal(await factory.QueryDbAsync(db => db.SystemRoles.Single(r => r.Id != role.Id).Id), setDefault.GetProperty("previous").GetProperty("id").GetGuid());
    }

    /// <summary>모든 필드를 최대 길이로 바꾸는 기록도 상한에 든다 (한글은 JSON에서 글자마다 6자로 늘어난다).</summary>
    [Fact]
    public async Task The_largest_role_change_fits_in_one_record()
    {
        using var factory = new RanaApiFactory();
        var admin = await AdminAsync(factory);
        var created = await admin.PostAsJsonAsync(Roles, new { name = new string('가', RoleName.MaxLength), description = new string('나', RoleName.DescriptionMaxLength) });
        var role = (await created.Content.ReadFromJsonAsync<Rana.Api.Features.Roles.RoleResponse>())!;

        var response = await admin.PatchAsJsonAsync($"{Roles}/{role.Id}", new
        {
            version = role.Version,
            name = new string('다', RoleName.MaxLength),
            description = new string('라', RoleName.DescriptionMaxLength),
            actions = new[] { Create, Chat },
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changes = DetailsOf(Assert.Single(await factory.LogsAsync(AuditEvents.RoleUpdated))).GetProperty("changes");
        Assert.Equal(new string('라', RoleName.DescriptionMaxLength), changes.GetProperty("description").GetProperty("after").GetString());
    }

    [Fact]
    public async Task A_patch_that_changes_nothing_leaves_no_record()
    {
        using var factory = new RanaApiFactory();
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers", Create);

        (await admin.PatchAsJsonAsync($"{Roles}/{role.Id}", new { version = role.Version, name = " writers ", actions = new[] { Create, Create } })).EnsureSuccessStatusCode();

        Assert.Empty(await factory.LogsAsync(AuditEvents.RoleUpdated));
        Assert.Equal(role.Version, (await admin.RoleAsync(role.Id)).Version);
    }

    [Fact]
    public async Task Deleting_a_role_records_a_revoke_for_each_living_holder()
    {
        using var factory = new RanaApiFactory();
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers", Create);
        var alice = (await factory.CreateUserAsync("alice", Password, roleIds: [role.Id])).User.Id;
        var bob = (await factory.CreateUserAsync("bob", Password, roleIds: [role.Id])).User.Id;
        var gone = (await factory.CreateUserAsync("gone", Password, roleIds: [role.Id])).User.Id;
        (await admin.DeleteAsync($"{Users}/{gone}")).EnsureSuccessStatusCode();

        (await admin.DeleteAsync($"{Roles}/{role.Id}")).EnsureSuccessStatusCode();

        var deleted = DetailsOf(Assert.Single(await AboutAsync(factory, AuditEvents.RoleDeleted, role.Id)));
        Assert.Equal(("writers", 2), (deleted.GetProperty("name").GetString(), deleted.GetProperty("unassignedFrom").GetInt32()));
        var revoked = (await factory.LogsAsync(AuditEvents.RoleUnassigned)).Where(l => DetailsOf(l).GetProperty("cause").GetString() == "role_deleted").ToList();
        Assert.Equal([alice, bob], revoked.Select(l => l.TargetId!.Value).Order());
        Assert.All(revoked, log => AssertRole(log, role.Id, "writers", "role_deleted"));
    }

    [Fact]
    public async Task Assigning_and_unassigning_name_the_user_and_the_role()
    {
        using var factory = new RanaApiFactory();
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers");
        var memberId = (await factory.CreateUserAsync("member", Password, roleIds: [])).User.Id;

        (await admin.AssignAsync(memberId, role.Id)).EnsureSuccessStatusCode();
        (await admin.UnassignAsync(memberId, role.Id)).EnsureSuccessStatusCode();

        var assigned = Assert.Single(await AboutAsync(factory, AuditEvents.RoleAssigned, memberId));
        Assert.Equal((AuditTargets.User, await factory.IdOfAsync("boss"), AuditVia.Web), (assigned.TargetType, assigned.ActorId, assigned.Via));
        AssertRole(assigned, role.Id, "writers", "assigned");
        AssertRole(Assert.Single(await AboutAsync(factory, AuditEvents.RoleUnassigned, memberId)), role.Id, "writers", "unassigned");
    }

    [Fact]
    public async Task Creating_an_account_records_the_roles_it_gets()
    {
        using var factory = new RanaApiFactory();
        var admin = await AdminAsync(factory);
        var writers = await admin.CreateRoleAsync("writers");
        var defaultId = await factory.DefaultRoleIdAsync();
        var defaultName = (await admin.RoleAsync(defaultId)).Name;

        var plain = await admin.PostAsJsonAsync(Users, new { username = "plain", password = Password });
        var chosen = await admin.PostAsJsonAsync(Users, new { username = "chosen", password = Password, isAdmin = true, roleIds = new[] { writers.Id } });
        var plainId = (await plain.Content.ReadFromJsonAsync<CreateUserResponse>())!.User.Id;
        var chosenId = (await chosen.Content.ReadFromJsonAsync<CreateUserResponse>())!.User.Id;

        AssertRole(Assert.Single(await AboutAsync(factory, AuditEvents.RoleAssigned, plainId)), defaultId, defaultName, "created");
        AssertRole(Assert.Single(await AboutAsync(factory, AuditEvents.RoleAssigned, chosenId)), writers.Id, "writers", "created");
        Assert.Single(await AboutAsync(factory, AuditEvents.UserPromoted, chosenId));
    }

    [Fact]
    public async Task Deleting_and_restoring_an_account_record_its_roles_going_and_coming_back()
    {
        using var factory = new RanaApiFactory();
        var admin = await AdminAsync(factory);
        var writers = await admin.CreateRoleAsync("writers");
        var memberId = (await factory.CreateUserAsync("member", Password, roleIds: [writers.Id])).User.Id;

        (await admin.DeleteAsync($"{Users}/{memberId}")).EnsureSuccessStatusCode();
        (await admin.PostAsync($"{Users}/{memberId}/restore", null)).EnsureSuccessStatusCode();

        AssertRole(Assert.Single(await AboutAsync(factory, AuditEvents.RoleUnassigned, memberId)), writers.Id, "writers", "deleted");
        var assigned = await AboutAsync(factory, AuditEvents.RoleAssigned, memberId);
        AssertRole(Assert.Single(assigned, log => DetailsOf(log).GetProperty("cause").GetString() == "restored"), writers.Id, "writers", "restored");
    }

    /// <summary>
    /// 복구는 돌아올 역할을 트랜잭션 안에서 읽는다. 밖에서 읽으면 읽기와 저장 사이에 그 역할이 지워져,
    /// 없는 역할을 되찾았다는 기록이 회수 기록 없이 남는다 (그 틈은 짧아 동시 요청으로는 재현되지 않으므로 실행 위치를 본다).
    /// </summary>
    [Fact]
    public async Task Restoring_reads_the_returning_roles_inside_its_transaction()
    {
        var watch = new WatchQueriesInterceptor(sql => sql.Contains("FROM \"user_roles\"", StringComparison.Ordinal));
        using var factory = new RanaApiFactory(services: With(watch));
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers");
        var memberId = (await factory.CreateUserAsync("member", Password, roleIds: [role.Id])).User.Id;
        (await admin.DeleteAsync($"{Users}/{memberId}")).EnsureSuccessStatusCode();

        // 응답을 만들 때 다시 읽는 역할 목록은 빼려고 HTTP가 아니라 서비스를 바로 부른다.
        await using var scope = factory.Services.CreateAsyncScope();
        watch.Armed = true;
        var restored = await scope.ServiceProvider.GetRequiredService<UserAdminService>().RestoreAsync(memberId, CancellationToken.None);
        watch.Armed = false;

        Assert.Null(restored.Error);
        Assert.NotEmpty(watch.InTransaction);
        Assert.All(watch.InTransaction, Assert.True);
    }

    [Fact]
    public async Task The_first_admin_gets_its_role_from_the_server_command()
    {
        using var factory = new RanaApiFactory();

        Assert.Equal(0, await CreateAdminCommand.RunAsync(factory.Services, "chief"));

        var assigned = Assert.Single(await AboutAsync(factory, AuditEvents.RoleAssigned, await factory.IdOfAsync("chief")));
        Assert.Equal((AuditActorKind.ServerCommand, AuditVia.Cli), (assigned.ActorKind, assigned.Via));
    }

    [Fact]
    public async Task Records_keep_the_role_name_of_their_time()
    {
        using var factory = new RanaApiFactory();
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers");
        var memberId = (await factory.CreateUserAsync("member", Password, roleIds: [])).User.Id;
        (await admin.AssignAsync(memberId, role.Id)).EnsureSuccessStatusCode();

        (await admin.PatchAsJsonAsync($"{Roles}/{role.Id}", new { version = role.Version, name = "authors" })).EnsureSuccessStatusCode();
        (await admin.DeleteAsync($"{Roles}/{role.Id}")).EnsureSuccessStatusCode();

        AssertRole(Assert.Single(await AboutAsync(factory, AuditEvents.RoleAssigned, memberId)), role.Id, "writers", "assigned");
        Assert.Equal("writers", DetailsOf(Assert.Single(await AboutAsync(factory, AuditEvents.RoleCreated, role.Id))).GetProperty("name").GetString());
        Assert.Equal("authors", DetailsOf(Assert.Single(await AboutAsync(factory, AuditEvents.RoleDeleted, role.Id))).GetProperty("name").GetString());
    }

    // ── 원자성: 기록이 실패하면 바꾸는 일도 되돌려진다 ──

    [Fact]
    public async Task Creating_a_role_is_undone_when_its_record_fails()
    {
        var failing = new FailAuditInterceptor(AuditEvents.RoleCreated) { Armed = false };
        using var factory = new RanaApiFactory(services: With(failing));
        var admin = await AdminAsync(factory);
        failing.Armed = true;

        var response = await admin.PostAsJsonAsync(Roles, new { name = "writers" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(1, await factory.QueryDbAsync(db => db.SystemRoles.Count()));
    }

    [Fact]
    public async Task Changing_a_role_is_undone_when_its_record_fails()
    {
        using var factory = new RanaApiFactory(services: With(new FailAuditInterceptor(AuditEvents.RoleUpdated)));
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers", Create);

        var response = await admin.PatchAsJsonAsync($"{Roles}/{role.Id}", new { version = role.Version, name = "authors", actions = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var stored = await admin.RoleAsync(role.Id);
        Assert.Equal(("writers", role.Version), (stored.Name, stored.Version));
        Assert.Equal([Create], stored.Actions);
    }

    [Theory]
    [InlineData(AuditEvents.RoleDeleted)]
    [InlineData(AuditEvents.RoleUnassigned)]
    public async Task Deleting_a_role_is_undone_when_a_record_fails(string @event)
    {
        using var factory = new RanaApiFactory(services: With(new FailAuditInterceptor(@event)));
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers", Create);
        var memberId = (await factory.CreateUserAsync("member", Password, roleIds: [role.Id])).User.Id;

        var response = await admin.DeleteAsync($"{Roles}/{role.Id}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal([role.Id], await factory.RoleIdsOfAsync(memberId));
    }

    [Fact]
    public async Task Setting_the_default_is_undone_when_its_record_fails()
    {
        using var factory = new RanaApiFactory(services: With(new FailAuditInterceptor(AuditEvents.RoleMadeDefault)));
        var admin = await AdminAsync(factory);
        var oldDefault = await factory.DefaultRoleIdAsync();
        var role = await admin.CreateRoleAsync("writers");

        var response = await admin.PostAsync($"{Roles}/{role.Id}/default", null);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(oldDefault, await factory.DefaultRoleIdAsync());
    }

    [Fact]
    public async Task Assigning_is_undone_when_its_record_fails()
    {
        using var factory = new RanaApiFactory(services: With(new FailAuditInterceptor(AuditEvents.RoleAssigned)));
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers");
        var memberId = (await factory.CreateUserAsync("member", Password, roleIds: [])).User.Id;

        var response = await admin.AssignAsync(memberId, role.Id);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await factory.RoleIdsOfAsync(memberId));
    }

    [Fact]
    public async Task Unassigning_is_undone_when_its_record_fails()
    {
        using var factory = new RanaApiFactory(services: With(new FailAuditInterceptor(AuditEvents.RoleUnassigned)));
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers");
        var memberId = (await factory.CreateUserAsync("member", Password, roleIds: [role.Id])).User.Id;

        var response = await admin.UnassignAsync(memberId, role.Id);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal([role.Id], await factory.RoleIdsOfAsync(memberId));
    }

    [Fact]
    public async Task Creating_an_account_is_undone_when_its_default_role_record_fails()
    {
        using var factory = new RanaApiFactory(services: With(new FailAuditInterceptor(AuditEvents.RoleAssigned)));
        var admin = await AdminAsync(factory);

        var response = await admin.PostAsJsonAsync(Users, new { username = "member", password = Password });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(await factory.QueryDbAsync(db => db.Users.Any(u => u.NormalizedUsername == "member")));
        var bossId = await factory.IdOfAsync("boss");
        Assert.All(await factory.LogsAsync(AuditEvents.UserCreated), log => Assert.Equal(bossId, log.TargetId));
    }

    [Fact]
    public async Task Creating_an_account_is_undone_when_its_default_role_cannot_be_assigned()
    {
        using var factory = new RanaApiFactory(services: With(new FailOnCommandInterceptor(sql => sql.Contains("INSERT INTO \"user_roles\"", StringComparison.Ordinal))));
        var admin = await AdminAsync(factory);

        var response = await admin.PostAsJsonAsync(Users, new { username = "member", password = Password });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(await factory.QueryDbAsync(db => db.Users.Any(u => u.NormalizedUsername == "member")));
    }

    [Fact]
    public async Task Deleting_an_account_is_undone_when_its_role_record_fails()
    {
        using var factory = new RanaApiFactory(services: With(new FailAuditInterceptor(AuditEvents.RoleUnassigned)));
        var admin = await AdminAsync(factory);
        var memberId = (await factory.CreateUserAsync("member", Password)).User.Id;

        var response = await admin.DeleteAsync($"{Users}/{memberId}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Null(await factory.QueryDbAsync(db => db.Users.Single(u => u.Id == memberId).DeletedAt));
    }

    [Fact]
    public async Task Restoring_an_account_is_undone_when_its_role_record_fails()
    {
        var failing = new FailAuditInterceptor(AuditEvents.RoleAssigned) { Armed = false };
        using var factory = new RanaApiFactory(services: With(failing));
        var admin = await AdminAsync(factory);
        var memberId = (await factory.CreateUserAsync("member", Password)).User.Id;
        (await admin.DeleteAsync($"{Users}/{memberId}")).EnsureSuccessStatusCode();
        failing.Armed = true;

        var response = await admin.PostAsync($"{Users}/{memberId}/restore", null);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.NotNull(await factory.QueryDbAsync(db => db.Users.Single(u => u.Id == memberId).DeletedAt));
    }

    // ── 재시도: 직렬화 실패로 처음부터 다시 해도 바뀐 것과 기록은 한 번씩 ──

    [Fact]
    public async Task A_retried_account_creation_is_recorded_once()
    {
        using var factory = new RanaApiFactory(services: With(new SerializationFailureOnceInterceptor(AuditEvents.RoleAssigned)));
        var admin = await AdminAsync(factory);

        var response = await admin.PostAsJsonAsync(Users, new { username = "member", password = Password });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var memberId = await factory.IdOfAsync("member");
        Assert.Single(await AboutAsync(factory, AuditEvents.UserCreated, memberId));
        Assert.Single(await AboutAsync(factory, AuditEvents.RoleAssigned, memberId));
        Assert.Single(await factory.RoleIdsOfAsync(memberId));
        Assert.Equal(1, await factory.QueryDbAsync(db => db.Users.Count(u => u.NormalizedUsername == "member")));
    }

    [Theory]
    [InlineData(AuditEvents.RoleDeleted)]
    [InlineData(AuditEvents.RoleMadeDefault)]
    public async Task Retried_role_changes_are_recorded_once(string @event)
    {
        using var factory = new RanaApiFactory(services: With(new SerializationFailureOnceInterceptor(@event)));
        var admin = await AdminAsync(factory);
        var role = await admin.CreateRoleAsync("writers");

        var response = @event == AuditEvents.RoleDeleted
            ? await admin.DeleteAsync($"{Roles}/{role.Id}")
            : await admin.PostAsync($"{Roles}/{role.Id}/default", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Single(await factory.LogsAsync(@event));
    }
}
