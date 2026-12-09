using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Commands;
using Rana.Api.Features.Admin;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Roles;
using Rana.Api.Localization;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using static Rana.Api.Tests.PermissionTestKit;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>시스템 역할 관리, 기본 역할, 배정 (관리자 전용).</summary>
public sealed class RoleAdminTests : IDisposable
{
    private static readonly string Create = SystemActions.ProjectCreate.Key;
    private static readonly string Chat = SystemActions.ChatCreateGroup.Key;
    private const string Users = "/api/v1/admin/users";
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private Task<HttpClient> AdminAsync() => _factory.SignedInAsync("boss", isAdmin: true);

    private static Task<HttpResponseMessage> PostRoleAsync(HttpClient admin, object body) => admin.PostAsJsonAsync(Roles, body);

    private static Task<HttpResponseMessage> PatchRoleAsync(HttpClient admin, Guid roleId, object body) => admin.PatchAsJsonAsync($"{Roles}/{roleId}", body);

    private static Task<HttpResponseMessage> SetDefaultAsync(HttpClient admin, Guid roleId) => admin.PostAsync($"{Roles}/{roleId}/default", null);

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await ProblemCodeAsync(response));
    }

    private static async Task<JsonElement> ParamsAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("params");

    private Task<List<Guid>> DefaultsAsync() => _factory.QueryDbAsync(db => db.SystemRoles.Where(r => r.IsDefault).Select(r => r.Id).ToList());

    private async Task<Guid> CreateUserViaApiAsync(HttpClient admin, object body)
    {
        var response = await admin.PostAsJsonAsync(Users, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreateUserResponse>())!.User.Id;
    }

    // ── B. 시스템 역할 ──

    [Fact]
    public async Task A_name_is_trimmed_and_must_be_1_to_64_characters_and_a_description_up_to_1024()
    {
        var admin = await AdminAsync();

        Assert.Equal("Dev", (await admin.CreateRoleAsync("  Dev  ")).Name);
        Assert.Equal(64, (await admin.CreateRoleAsync(new string('a', 64))).Name.Length);
        await AssertProblemAsync(await PostRoleAsync(admin, new { name = "   " }), HttpStatusCode.BadRequest, "role_name_empty");
        await AssertProblemAsync(await PostRoleAsync(admin, new { name = new string('b', 65) }), HttpStatusCode.BadRequest, "role_name_too_long");
        Assert.Equal(HttpStatusCode.Created, (await PostRoleAsync(admin, new { name = "long", description = new string('d', 1024) })).StatusCode);
        await AssertProblemAsync(await PostRoleAsync(admin, new { name = "longer", description = new string('d', 1025) }), HttpStatusCode.BadRequest, "role_description_too_long");
    }

    [Fact]
    public async Task Names_are_unique_ignoring_case_and_unicode_normalization()
    {
        var admin = await AdminAsync();
        await admin.CreateRoleAsync("Dev");
        await admin.CreateRoleAsync("개발".Normalize(NormalizationForm.FormC));

        await AssertProblemAsync(await PostRoleAsync(admin, new { name = "dev" }), HttpStatusCode.Conflict, "role_name_taken");
        await AssertProblemAsync(await PostRoleAsync(admin, new { name = "개발".Normalize(NormalizationForm.FormD) }), HttpStatusCode.Conflict, "role_name_taken");
    }

    [Fact]
    public async Task Creating_the_same_name_at_once_makes_one_role()
    {
        var admin = await AdminAsync();

        var responses = await Task.WhenAll(PostRoleAsync(admin, new { name = "Ops" }), PostRoleAsync(admin, new { name = "ops" }));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        Assert.Equal(1, await _factory.QueryDbAsync(db => db.SystemRoles.Count(r => r.NormalizedName == "ops")));
    }

    [Fact]
    public async Task Unknown_and_project_actions_are_refused_naming_the_action()
    {
        var admin = await AdminAsync();

        var unknown = await PostRoleAsync(admin, new { name = "a", actions = new[] { "no.such_action" } });
        await AssertProblemAsync(unknown, HttpStatusCode.BadRequest, "action_unknown");
        Assert.Equal("no.such_action", (await ParamsAsync(unknown)).GetProperty("action").GetString());

        var wrongScope = await PostRoleAsync(admin, new { name = "b", actions = new[] { ProjectActions.TaskCreate.Key } });
        await AssertProblemAsync(wrongScope, HttpStatusCode.BadRequest, "action_wrong_scope");
        Assert.Equal(ProjectActions.TaskCreate.Key, (await ParamsAsync(wrongScope)).GetProperty("action").GetString());
    }

    [Fact]
    public async Task Repeated_actions_are_stored_once_and_omitted_actions_are_none_but_null_is_refused()
    {
        var admin = await AdminAsync();

        Assert.Equal([Create, Chat], (await admin.CreateRoleAsync("twice", Chat, Create, Chat)).Actions);
        Assert.Empty((await admin.CreateRoleAsync("none")).Actions);
        await AssertProblemAsync(await PostRoleAsync(admin, new { name = "null", actions = (string[]?)null }), HttpStatusCode.BadRequest, "invalid_request");
    }

    [Fact]
    public async Task List_and_detail_show_name_description_actions_default_and_version()
    {
        var admin = await AdminAsync();
        var created = await PostRoleAsync(admin, new { name = "writers", description = "글을 쓰는 사람", actions = new[] { Create } });
        var id = (await created.Content.ReadFromJsonAsync<RoleResponse>())!.Id;

        var list = (await admin.GetFromJsonAsync<RoleListResponse>(Roles))!;
        var detail = await admin.RoleAsync(id);

        Assert.Equal(2, list.Roles.Count);
        Assert.Single(list.Roles, r => r.IsDefault);
        Assert.Equal(("writers", "글을 쓰는 사람", false, 0), (detail.Name, detail.Description, detail.IsDefault, detail.Version));
        Assert.Equal([Create], detail.Actions);
        await AssertProblemAsync(await admin.GetAsync($"{Roles}/{Guid.CreateVersion7()}"), HttpStatusCode.NotFound, "role_not_found");
    }

    [Fact]
    public async Task Patch_changes_only_what_was_sent_and_replaces_actions_whole()
    {
        var admin = await AdminAsync();
        var created = (await (await PostRoleAsync(admin, new { name = "writers", description = "설명", actions = new[] { Create, Chat } })).Content.ReadFromJsonAsync<RoleResponse>())!;

        var renamed = await PatchRoleAsync(admin, created.Id, new { version = created.Version, name = "authors" });
        var afterRename = (await renamed.Content.ReadFromJsonAsync<RoleResponse>())!;
        Assert.Equal(("authors", "설명", 1), (afterRename.Name, afterRename.Description, afterRename.Version));
        Assert.Equal([Create, Chat], afterRename.Actions);

        var replaced = await PatchRoleAsync(admin, created.Id, new { version = afterRename.Version, actions = new[] { Chat } });
        Assert.Equal([Chat], (await replaced.Content.ReadFromJsonAsync<RoleResponse>())!.Actions);
    }

    [Fact]
    public async Task Patch_needs_a_version_and_refuses_isDefault()
    {
        var admin = await AdminAsync();
        var role = await admin.CreateRoleAsync("writers");

        await AssertProblemAsync(await PatchRoleAsync(admin, role.Id, new { name = "x" }), HttpStatusCode.BadRequest, "invalid_request");
        await AssertProblemAsync(await PatchRoleAsync(admin, role.Id, new { version = role.Version, isDefault = true }), HttpStatusCode.BadRequest, "role_default_not_editable");
        await AssertProblemAsync(await PatchRoleAsync(admin, Guid.CreateVersion7(), new { version = 0, name = "x" }), HttpStatusCode.NotFound, "role_not_found");
    }

    [Fact]
    public async Task A_stale_patch_is_refused_and_does_not_bring_back_revoked_actions()
    {
        var admin = await AdminAsync();
        var role = await admin.CreateRoleAsync("writers", Create, Chat);
        (await PatchRoleAsync(admin, role.Id, new { version = role.Version, actions = new[] { Chat } })).EnsureSuccessStatusCode();

        var stale = await PatchRoleAsync(admin, role.Id, new { version = role.Version, actions = new[] { Create, Chat } });

        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "role_changed");
        Assert.Equal([Chat], (await admin.RoleAsync(role.Id)).Actions);
    }

    [Fact]
    public async Task Two_patches_from_the_same_version_at_once_let_only_one_through()
    {
        var admin = await AdminAsync();
        var role = await admin.CreateRoleAsync("writers", Create, Chat);

        var responses = await Task.WhenAll(
            PatchRoleAsync(admin, role.Id, new { version = role.Version, actions = new[] { Create } }),
            PatchRoleAsync(admin, role.Id, new { version = role.Version, actions = new[] { Chat } }));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        Assert.Equal(1, (await admin.RoleAsync(role.Id)).Version);
    }

    [Fact]
    public async Task Renaming_to_a_taken_name_conflicts_but_changing_only_the_case_of_its_own_name_works()
    {
        var admin = await AdminAsync();
        await admin.CreateRoleAsync("readers");
        var role = await admin.CreateRoleAsync("writers");

        await AssertProblemAsync(await PatchRoleAsync(admin, role.Id, new { version = role.Version, name = "READERS" }), HttpStatusCode.Conflict, "role_name_taken");
        var recased = await PatchRoleAsync(admin, role.Id, new { version = role.Version, name = "Writers" });

        Assert.Equal(HttpStatusCode.OK, recased.StatusCode);
        Assert.Equal("Writers", (await admin.RoleAsync(role.Id)).Name);
    }

    [Fact]
    public async Task Deleting_a_role_removes_its_assignments()
    {
        var admin = await AdminAsync();
        var role = await admin.CreateRoleAsync("writers", Create);
        var memberId = (await _factory.CreateUserAsync("member", Password, roleIds: [role.Id])).User.Id;

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Roles}/{role.Id}")).StatusCode);

        Assert.Empty(await _factory.RoleIdsOfAsync(memberId));
        await AssertProblemAsync(await admin.DeleteAsync($"{Roles}/{role.Id}"), HttpStatusCode.NotFound, "role_not_found");
    }

    [Fact]
    public async Task Deleting_and_assigning_a_role_at_once_is_never_a_server_error()
    {
        var admin = await AdminAsync();
        var memberId = (await _factory.CreateUserAsync("member", Password, roleIds: [])).User.Id;
        var role = await admin.CreateRoleAsync("writers", Create);

        var responses = await Task.WhenAll(admin.DeleteAsync($"{Roles}/{role.Id}"), admin.AssignAsync(memberId, role.Id));

        Assert.All(responses, r => Assert.True((int)r.StatusCode < 500, $"{r.StatusCode}"));
        Assert.Empty(await _factory.RoleIdsOfAsync(memberId));
    }

    [Fact]
    public async Task A_regular_user_cannot_manage_roles_whatever_actions_they_hold()
    {
        await AdminAsync();
        var member = await _factory.SignedInAsync("member");

        await AssertProblemAsync(await member.GetAsync(Roles), HttpStatusCode.Forbidden, "forbidden");
        await AssertProblemAsync(await member.PostAsJsonAsync(Roles, new { name = "mine" }), HttpStatusCode.Forbidden, "forbidden");
    }

    [Fact]
    public async Task An_admin_who_must_change_the_password_waits()
    {
        var admin = await AdminAsync();
        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "boss").MustChangePassword = true);

        await AssertProblemAsync(await admin.GetAsync(Roles), HttpStatusCode.Forbidden, "password_change_required");
    }

    // ── C. 기본 역할 ──

    [Fact]
    public async Task The_default_role_is_planted_once_at_startup_by_the_server()
    {
        var catalog = _factory.Services.GetRequiredService<MessageCatalog>();

        var role = Assert.Single(await _factory.QueryDbAsync(db => db.SystemRoles.ToList()));
        Assert.True(role.IsDefault);
        Assert.Equal(catalog.Get(catalog.DefaultLocale, "roles.defaultName"), role.Name);
        Assert.Equal(RoleSeeder.DefaultActions, role.Actions);

        var planted = Assert.Single(await _factory.LogsAsync(AuditEvents.RoleCreated));
        Assert.Equal((AuditActorKind.System, AuditVia.Server, role.Id), (planted.ActorKind, planted.Via, planted.TargetId));
    }

    [Fact]
    public async Task The_first_admin_from_the_server_command_gets_the_default_role()
    {
        Assert.Equal(0, await CreateAdminCommand.RunAsync(_factory.Services, "chief"));

        var chiefId = await _factory.IdOfAsync("chief");
        Assert.Equal([await _factory.DefaultRoleIdAsync()], await _factory.RoleIdsOfAsync(chiefId));
    }

    [Fact]
    public async Task Planting_again_does_nothing_after_a_rename_or_a_moved_default()
    {
        var admin = await AdminAsync();
        var defaultId = await _factory.DefaultRoleIdAsync();
        var current = await admin.RoleAsync(defaultId);
        (await PatchRoleAsync(admin, defaultId, new { version = current.Version, name = "everyone" })).EnsureSuccessStatusCode();
        await RoleSeeder.SeedDefaultRoleAsync(_factory.Services, CancellationToken.None);

        var other = await admin.CreateRoleAsync("others");
        (await SetDefaultAsync(admin, other.Id)).EnsureSuccessStatusCode();
        await RoleSeeder.SeedDefaultRoleAsync(_factory.Services, CancellationToken.None);

        Assert.Equal(2, await _factory.QueryDbAsync(db => db.SystemRoles.Count()));
        Assert.Single(await _factory.LogsAsync(AuditEvents.RoleCreated), log => log.ActorKind == AuditActorKind.System);
    }

    [Fact]
    public async Task Two_servers_starting_at_once_plant_one_default()
    {
        await _factory.WithDbAsync(db => db.Database.ExecuteSqlRaw("DELETE FROM system_roles"));

        await Task.WhenAll(
            RoleSeeder.SeedDefaultRoleAsync(_factory.Services, CancellationToken.None),
            RoleSeeder.SeedDefaultRoleAsync(_factory.Services, CancellationToken.None));

        Assert.Single(await DefaultsAsync());
    }

    [Fact]
    public async Task New_accounts_get_the_default_role_unless_roles_are_chosen()
    {
        var admin = await AdminAsync();
        var writers = await admin.CreateRoleAsync("writers", Create);
        var defaultId = await _factory.DefaultRoleIdAsync();

        var omitted = await CreateUserViaApiAsync(admin, new { username = "omitted", password = Password });
        var none = await CreateUserViaApiAsync(admin, new { username = "none", password = Password, roleIds = Array.Empty<Guid>() });
        var chosen = await CreateUserViaApiAsync(admin, new { username = "chosen", password = Password, roleIds = new[] { writers.Id, writers.Id } });

        Assert.Equal([defaultId], await _factory.RoleIdsOfAsync(omitted));
        Assert.Empty(await _factory.RoleIdsOfAsync(none));
        Assert.Equal([writers.Id], await _factory.RoleIdsOfAsync(chosen));
    }

    [Fact]
    public async Task Without_a_default_role_new_accounts_get_none()
    {
        var admin = await AdminAsync();
        await _factory.WithDbAsync(db => db.Database.ExecuteSqlRaw("DELETE FROM system_roles"));

        var memberId = await CreateUserViaApiAsync(admin, new { username = "member", password = Password });

        Assert.Empty(await _factory.RoleIdsOfAsync(memberId));
    }

    [Fact]
    public async Task An_unknown_role_among_the_chosen_ones_creates_nothing()
    {
        var admin = await AdminAsync();
        var writers = await admin.CreateRoleAsync("writers", Create);

        var response = await admin.PostAsJsonAsync(Users, new { username = "member", password = Password, roleIds = new[] { writers.Id, Guid.CreateVersion7() } });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "role_unknown");
        Assert.False(await _factory.QueryDbAsync(db => db.Users.Any(u => u.NormalizedUsername == "member")));
        var bossId = await _factory.IdOfAsync("boss");
        Assert.All(await _factory.LogsAsync(AuditEvents.RoleAssigned), log => Assert.Equal(bossId, log.TargetId));
    }

    [Fact]
    public async Task The_default_role_cannot_be_deleted()
    {
        var admin = await AdminAsync();

        await AssertProblemAsync(await admin.DeleteAsync($"{Roles}/{await _factory.DefaultRoleIdAsync()}"), HttpStatusCode.Conflict, "role_is_default");
    }

    [Fact]
    public async Task Setting_the_default_moves_it_and_repeating_or_an_unknown_role_changes_nothing()
    {
        var admin = await AdminAsync();
        var oldDefault = await _factory.DefaultRoleIdAsync();
        var writers = await admin.CreateRoleAsync("writers");

        Assert.Equal(HttpStatusCode.NoContent, (await SetDefaultAsync(admin, writers.Id)).StatusCode);
        Assert.Equal([writers.Id], await DefaultsAsync());
        Assert.False((await admin.RoleAsync(oldDefault)).IsDefault);

        Assert.Equal(HttpStatusCode.NoContent, (await SetDefaultAsync(admin, writers.Id)).StatusCode);
        Assert.Single(await _factory.LogsAsync(AuditEvents.RoleMadeDefault));
        await AssertProblemAsync(await SetDefaultAsync(admin, Guid.CreateVersion7()), HttpStatusCode.NotFound, "role_not_found");
        Assert.Equal([writers.Id], await DefaultsAsync());
    }

    [Fact]
    public async Task A_target_deleted_between_turning_off_and_turning_on_leaves_the_old_default()
    {
        var target = Guid.Empty;
        // 옛 기본을 끈 문장 바로 뒤, 새 기본을 켜기 전에 대상이 지워진 것처럼 만든다.
        var deleteTarget = new RunAfterCommandInterceptor(
            sql => sql.Contains("UPDATE \"system_roles\"", StringComparison.Ordinal),
            "DELETE FROM system_roles WHERE upper(id) = upper($p0)",
            () => target.ToString());
        using var factory = new RanaApiFactory(services: AuditTestKit.With(deleteTarget));
        var admin = await factory.SignedInAsync("boss", isAdmin: true);
        var oldDefault = await factory.DefaultRoleIdAsync();
        target = (await admin.CreateRoleAsync("writers")).Id;

        deleteTarget.Armed = true;
        var response = await SetDefaultAsync(admin, target);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "role_not_found");
        Assert.Equal([oldDefault], await factory.QueryDbAsync(db => db.SystemRoles.Where(r => r.IsDefault).Select(r => r.Id).ToList()));
        Assert.Empty(await factory.LogsAsync(AuditEvents.RoleMadeDefault));
    }

    [Fact]
    public async Task Setting_two_defaults_at_once_ends_with_exactly_one()
    {
        var admin = await AdminAsync();
        var a = await admin.CreateRoleAsync("a");
        var b = await admin.CreateRoleAsync("b");

        var responses = await Task.WhenAll(SetDefaultAsync(admin, a.Id), SetDefaultAsync(admin, b.Id));

        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict }));
        Assert.Single(await DefaultsAsync());
    }

    [Fact]
    public async Task Moving_the_default_keeps_what_existing_accounts_have()
    {
        var admin = await AdminAsync();
        var oldDefault = await _factory.DefaultRoleIdAsync();
        var memberId = (await _factory.CreateUserAsync("member", Password)).User.Id;
        var writers = await admin.CreateRoleAsync("writers");

        (await SetDefaultAsync(admin, writers.Id)).EnsureSuccessStatusCode();

        Assert.Equal([oldDefault], await _factory.RoleIdsOfAsync(memberId));
        Assert.Equal([writers.Id], await _factory.RoleIdsOfAsync((await _factory.CreateUserAsync("newcomer", Password)).User.Id));
    }

    [Fact]
    public async Task Creating_an_account_while_the_default_moves_and_the_old_one_goes_is_never_a_server_error()
    {
        var admin = await AdminAsync();
        var oldDefault = await _factory.DefaultRoleIdAsync();
        var writers = await admin.CreateRoleAsync("writers");

        var responses = await Task.WhenAll(
            admin.PostAsJsonAsync(Users, new { username = "member", password = Password }),
            SetDefaultAsync(admin, writers.Id),
            admin.DeleteAsync($"{Roles}/{oldDefault}"));

        Assert.All(responses, r => Assert.True((int)r.StatusCode < 500, $"{r.StatusCode}"));
        Assert.Single(await DefaultsAsync());
    }

    // ── D. 배정 ──

    [Fact]
    public async Task Assigning_is_idempotent_and_recorded_once()
    {
        var admin = await AdminAsync();
        var writers = await admin.CreateRoleAsync("writers");
        var memberId = (await _factory.CreateUserAsync("member", Password, roleIds: [])).User.Id;

        Assert.Equal(HttpStatusCode.NoContent, (await admin.AssignAsync(memberId, writers.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.AssignAsync(memberId, writers.Id)).StatusCode);
        var together = await Task.WhenAll(admin.AssignAsync(memberId, writers.Id), admin.AssignAsync(memberId, writers.Id));

        Assert.All(together, r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        Assert.Equal([writers.Id], await _factory.RoleIdsOfAsync(memberId));
        Assert.Single(await _factory.LogsAsync(AuditEvents.RoleAssigned), log => log.TargetId == memberId);
    }

    [Fact]
    public async Task Unassigning_is_idempotent_and_recorded_once()
    {
        var admin = await AdminAsync();
        var writers = await admin.CreateRoleAsync("writers");
        var memberId = (await _factory.CreateUserAsync("member", Password, roleIds: [writers.Id])).User.Id;

        Assert.Equal(HttpStatusCode.NoContent, (await admin.UnassignAsync(memberId, writers.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.UnassignAsync(memberId, writers.Id)).StatusCode);

        Assert.Empty(await _factory.RoleIdsOfAsync(memberId));
        Assert.Single(await _factory.LogsAsync(AuditEvents.RoleUnassigned));
    }

    [Fact]
    public async Task Only_system_roles_can_be_assigned()
    {
        var admin = await AdminAsync();
        var memberId = (await _factory.CreateUserAsync("member", Password, roleIds: [])).User.Id;
        var project = new Project { Key = "RANA", Name = "라나", OwnerId = memberId };
        var projectRole = new ProjectRole { ProjectId = project.Id, Name = "writers", NormalizedName = "writers" };
        await _factory.WithDbAsync(db => db.AddRange(project, projectRole));

        await AssertProblemAsync(await admin.AssignAsync(memberId, Guid.CreateVersion7()), HttpStatusCode.NotFound, "role_not_found");
        await AssertProblemAsync(await admin.AssignAsync(memberId, projectRole.Id), HttpStatusCode.NotFound, "role_not_found");
        await AssertProblemAsync(await admin.UnassignAsync(memberId, projectRole.Id), HttpStatusCode.NotFound, "role_not_found");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("deleted")]
    [InlineData("bot")]
    public async Task Roles_go_only_to_living_people(string kind)
    {
        var admin = await AdminAsync();
        var writers = await admin.CreateRoleAsync("writers");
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

        await AssertProblemAsync(await admin.AssignAsync(id, writers.Id), HttpStatusCode.NotFound, "user_not_found");
        await AssertProblemAsync(await admin.UnassignAsync(id, writers.Id), HttpStatusCode.NotFound, "user_not_found");
    }

    [Fact]
    public async Task Someone_who_must_change_the_password_can_still_be_given_a_role()
    {
        var admin = await AdminAsync();
        var writers = await admin.CreateRoleAsync("writers");
        var memberId = (await _factory.CreateUserAsync("member", password: null, roleIds: [])).User.Id;

        Assert.Equal(HttpStatusCode.NoContent, (await admin.AssignAsync(memberId, writers.Id)).StatusCode);
    }

    [Fact]
    public async Task The_admin_view_of_a_user_lists_their_roles()
    {
        var admin = await AdminAsync();
        var writers = await admin.CreateRoleAsync("writers");
        var memberId = (await _factory.CreateUserAsync("member", Password, roleIds: [writers.Id])).User.Id;

        var user = (await admin.GetFromJsonAsync<AdminUserResponse>($"{Users}/{memberId}"))!;
        var listed = (await admin.GetFromJsonAsync<UserListResponse>($"{Users}?search=member"))!;

        Assert.Equal([new RoleSummary(writers.Id, "writers")], user.Roles);
        Assert.Equal([new RoleSummary(writers.Id, "writers")], Assert.Single(listed.Users).Roles);
    }

    [Fact]
    public async Task Restoring_a_user_brings_back_their_roles()
    {
        var admin = await AdminAsync();
        var writers = await admin.CreateRoleAsync("writers");
        var memberId = (await _factory.CreateUserAsync("member", Password, roleIds: [writers.Id])).User.Id;

        (await admin.DeleteAsync($"{Users}/{memberId}")).EnsureSuccessStatusCode();
        (await admin.PostAsync($"{Users}/{memberId}/restore", null)).EnsureSuccessStatusCode();

        Assert.Equal([writers.Id], await _factory.RoleIdsOfAsync(memberId));
    }
}
