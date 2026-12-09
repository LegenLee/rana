using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Rana.Api.Features.Permissions;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>
/// 시스템 동작 검사 (RequireAction). 시험 엔드포인트(PermissionTestEndpoints)로 실제 인증, 필터, 정책 경로를 지난다.
/// 권한은 요청마다 DB에서 읽으므로, 바꾸면 다음 요청부터 반영된다.
/// </summary>
public sealed class SystemActionTests : IDisposable
{
    private static readonly string Create = SystemActions.ProjectCreate.Key;
    private static readonly string Chat = SystemActions.ChatCreateGroup.Key;
    private readonly RanaApiFactory _factory = new(services: PermissionTestEndpoints.Register);

    public void Dispose() => _factory.Dispose();

    private Task<HttpClient> AdminAsync() => _factory.SignedInAsync("boss", isAdmin: true);

    private async Task<MyPermissionsResponse> MineAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MyPermissionsResponse>("/api/v1/me/permissions", TestHttp.Json))!;

    [Fact]
    public async Task A_role_with_the_action_lets_it_through_and_otherwise_it_is_denied_naming_only_the_action()
    {
        var admin = await AdminAsync();
        var creators = await admin.CreateRoleAsync("creators", Create);
        var allowed = await _factory.SignedInAsync("allowed", roleIds: [creators.Id]);
        var denied = await _factory.SignedInAsync("denied", roleIds: []);

        Assert.Equal(HttpStatusCode.NoContent, await allowed.TryActionAsync(Create));

        var response = await denied.GetAsync($"/api/v1/test/actions/{Create}");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("permission_denied", problem.RootElement.GetProperty("code").GetString());
        var parameters = problem.RootElement.GetProperty("params");
        Assert.Equal(["action"], parameters.EnumerateObject().Select(p => p.Name));
        Assert.Equal(Create, parameters.GetProperty("action").GetString());
    }

    [Fact]
    public async Task Several_roles_add_up()
    {
        var admin = await AdminAsync();
        var creators = await admin.CreateRoleAsync("creators", Create);
        var talkers = await admin.CreateRoleAsync("talkers", Chat);
        var member = await _factory.SignedInAsync("member", roleIds: [creators.Id, talkers.Id]);

        Assert.Equal(HttpStatusCode.NoContent, await member.TryActionAsync(Create));
        Assert.Equal(HttpStatusCode.NoContent, await member.TryActionAsync(Chat));
    }

    [Fact]
    public async Task An_admin_needs_no_role()
    {
        var admin = await _factory.SignedInAsync("boss", isAdmin: true, roleIds: []);

        Assert.Equal(HttpStatusCode.NoContent, await admin.TryActionAsync(Create));
        Assert.Equal(HttpStatusCode.NoContent, await admin.TryActionAsync(Chat));
    }

    [Fact]
    public async Task The_default_role_lets_new_accounts_create_projects_and_group_chats()
    {
        var member = await _factory.SignedInAsync("member");

        Assert.Equal(HttpStatusCode.NoContent, await member.TryActionAsync(Create));
        Assert.Equal(HttpStatusCode.NoContent, await member.TryActionAsync(Chat));
    }

    [Fact]
    public async Task Taking_the_action_out_of_the_role_blocks_the_next_request()
    {
        var admin = await AdminAsync();
        var creators = await admin.CreateRoleAsync("creators", Create, Chat);
        var member = await _factory.SignedInAsync("member", roleIds: [creators.Id]);
        Assert.Equal(HttpStatusCode.NoContent, await member.TryActionAsync(Create));

        (await admin.PatchAsJsonAsync($"{PermissionTestKit.Roles}/{creators.Id}", new { version = creators.Version, actions = new[] { Chat } })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Forbidden, await member.TryActionAsync(Create));
        Assert.Equal(HttpStatusCode.NoContent, await member.TryActionAsync(Chat));
    }

    [Fact]
    public async Task Unassigning_the_role_blocks_the_next_request()
    {
        var admin = await AdminAsync();
        var creators = await admin.CreateRoleAsync("creators", Create);
        var member = await _factory.SignedInAsync("member", roleIds: [creators.Id]);

        (await admin.UnassignAsync(await _factory.IdOfAsync("member"), creators.Id)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Forbidden, await member.TryActionAsync(Create));
    }

    [Fact]
    public async Task Unassigning_the_default_role_from_an_existing_account_blocks_the_next_request()
    {
        var admin = await AdminAsync();
        var member = await _factory.SignedInAsync("member");
        Assert.Equal(HttpStatusCode.NoContent, await member.TryActionAsync(Create));

        (await admin.UnassignAsync(await _factory.IdOfAsync("member"), await _factory.DefaultRoleIdAsync())).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Forbidden, await member.TryActionAsync(Create));
    }

    [Fact]
    public async Task Deleting_the_role_blocks_the_next_request()
    {
        var admin = await AdminAsync();
        var creators = await admin.CreateRoleAsync("creators", Create);
        var member = await _factory.SignedInAsync("member", roleIds: [creators.Id]);

        (await admin.DeleteAsync($"{PermissionTestKit.Roles}/{creators.Id}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Forbidden, await member.TryActionAsync(Create));
    }

    [Fact]
    public async Task Deleting_the_user_ends_their_access()
    {
        var admin = await AdminAsync();
        var member = await _factory.SignedInAsync("member");

        (await admin.DeleteAsync($"/api/v1/admin/users/{await _factory.IdOfAsync("member")}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Unauthorized, await member.TryActionAsync(Create));
    }

    [Fact]
    public async Task Demoting_an_admin_without_roles_blocks_the_next_request()
    {
        var admin = await AdminAsync();
        var other = await _factory.SignedInAsync("other", isAdmin: true, roleIds: []);
        Assert.Equal(HttpStatusCode.NoContent, await other.TryActionAsync(Create));

        (await admin.PatchAsJsonAsync($"/api/v1/admin/users/{await _factory.IdOfAsync("other")}", new { isAdmin = false })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.Forbidden, await other.TryActionAsync(Create));
    }

    [Fact]
    public async Task Unknown_keys_and_project_keys_put_into_a_system_role_directly_are_ignored()
    {
        var admin = await AdminAsync();
        var odd = await admin.CreateRoleAsync("odd");
        await _factory.WithDbAsync(db => db.SystemRoles.Single(r => r.Id == odd.Id).Actions = [ProjectActions.TaskCreate.Key, "no.such_action"]);
        var member = await _factory.SignedInAsync("member", roleIds: [odd.Id]);

        Assert.Equal(HttpStatusCode.Forbidden, await member.TryActionAsync(Create));
        Assert.Empty((await MineAsync(member)).Actions);
    }

    [Fact]
    public async Task A_user_who_must_change_their_password_is_told_so_first()
    {
        var member = await _factory.SignedInAsync("member");
        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "member").MustChangePassword = true);

        var response = await member.GetAsync($"/api/v1/test/actions/{Create}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("password_change_required", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Signed_out_requests_are_unauthorized()
    {
        var response = await _factory.CreateClient().GetAsync($"/api/v1/test/actions/{Create}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Owning_or_managing_a_project_gives_no_system_action()
    {
        var member = await _factory.SignedInAsync("member", roleIds: []);
        var memberId = await _factory.IdOfAsync("member");
        var project = new Project { Key = "RANA", Name = "라나", OwnerId = memberId };
        await _factory.WithDbAsync(db =>
        {
            db.Projects.Add(project);
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = memberId, IsProjectAdmin = true, JoinedAt = DateTime.UtcNow });
        });

        Assert.Equal(HttpStatusCode.Forbidden, await member.TryActionAsync(Create));
    }

    [Fact]
    public async Task My_permissions_list_system_actions_from_my_roles()
    {
        var admin = await AdminAsync();
        var talkers = await admin.CreateRoleAsync("talkers", Chat);
        var member = await _factory.SignedInAsync("member", roleIds: [talkers.Id]);

        var mine = await MineAsync(member);

        Assert.False(mine.IsAdmin);
        Assert.Equal([Chat], mine.Actions);
    }

    [Fact]
    public async Task An_admin_has_every_system_action_in_my_permissions()
    {
        var admin = await _factory.SignedInAsync("chief", isAdmin: true, roleIds: []);

        var mine = await MineAsync(admin);

        Assert.True(mine.IsAdmin);
        Assert.Equal([Create, Chat], mine.Actions);
    }

    [Theory]
    [InlineData("/api/v1/me/permissions")]
    [InlineData("/api/v1/permissions/actions")]
    public async Task Permissions_wait_until_the_password_is_changed(string path)
    {
        var member = await _factory.SignedInAsync("member");
        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "member").MustChangePassword = true);

        var response = await member.GetAsync(path);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("password_change_required", await ProblemCodeAsync(response));
    }
}
