using Microsoft.EntityFrameworkCore;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using static Rana.Core.Permissions.ProjectAccess;

namespace Rana.Api.Tests;

/// <summary>
/// 프로젝트 판단을 DB에서 읽어 하는 경로 (PermissionService.JudgeProjectAsync)와 그것을 받치는 DB 제약.
/// 프로젝트 API가 아직 없어 시험 엔드포인트(PermissionTestEndpoints)로 부른다.
/// </summary>
public sealed class ProjectPermissionDbTests : IDisposable
{
    private readonly RanaApiFactory _factory = new(services: PermissionTestEndpoints.Register);

    public void Dispose() => _factory.Dispose();

    private async Task<Guid> ProjectAsync(Guid ownerId, string key, bool inTrash = false)
    {
        var project = new Project { Key = key, Name = key, OwnerId = ownerId, DeletedAt = inTrash ? DateTime.UtcNow : null };
        await _factory.WithDbAsync(db => db.Projects.Add(project));
        return project.Id;
    }

    private async Task<Guid> ProjectRoleAsync(Guid projectId, string name, params ProjectAction[] actions)
    {
        var role = new ProjectRole { ProjectId = projectId, Name = name, NormalizedName = RoleName.Normalize(name), Actions = [.. actions.Select(a => a.Key)] };
        await _factory.WithDbAsync(db => db.ProjectRoles.Add(role));
        return role.Id;
    }

    private Task JoinAsync(Guid projectId, Guid userId, bool isProjectAdmin = false, Guid[]? roleIds = null) =>
        _factory.WithDbAsync(db =>
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = userId, IsProjectAdmin = isProjectAdmin, JoinedAt = DateTime.UtcNow });
            db.ProjectMemberRoles.AddRange((roleIds ?? []).Select(roleId => new ProjectMemberRole { ProjectId = projectId, UserId = userId, RoleId = roleId }));
        });

    private async Task<(Guid OwnerId, Guid ProjectId)> OwnedProjectAsync(string key = "RANA")
    {
        var ownerId = (await _factory.CreateUserAsync("founder", PermissionTestKit.Password, roleIds: [])).User.Id;
        return (ownerId, await ProjectAsync(ownerId, key));
    }

    [Fact]
    public async Task A_member_acts_through_roles_of_that_project_and_outsiders_see_nothing()
    {
        var (_, projectId) = await OwnedProjectAsync();
        var writer = await ProjectRoleAsync(projectId, "writer", ProjectActions.TaskCreate);
        var member = await _factory.SignedInAsync("member", roleIds: []);
        await JoinAsync(projectId, await _factory.IdOfAsync("member"), roleIds: [writer]);
        var outsider = await _factory.SignedInAsync("outsider", roleIds: []);

        Assert.Equal(Allowed, await member.JudgeAsync(projectId, ProjectActions.TaskCreate));
        Assert.Equal(Denied, await member.JudgeAsync(projectId, ProjectActions.TaskDelete));
        Assert.Equal(None, await outsider.JudgeAsync(projectId, ProjectActions.TaskCreate));
        Assert.Equal(None, await member.JudgeAsync(Guid.CreateVersion7(), ProjectActions.TaskCreate));
    }

    [Fact]
    public async Task Turning_off_project_admin_applies_role_limits_from_the_next_request()
    {
        var (_, projectId) = await OwnedProjectAsync();
        var member = await _factory.SignedInAsync("member", roleIds: []);
        var memberId = await _factory.IdOfAsync("member");
        await JoinAsync(projectId, memberId, isProjectAdmin: true);
        Assert.Equal(Allowed, await member.JudgeAsync(projectId, ProjectActions.TaskDelete));

        await _factory.WithDbAsync(db => db.ProjectMembers.Single(m => m.UserId == memberId).IsProjectAdmin = false);

        Assert.Equal(Denied, await member.JudgeAsync(projectId, ProjectActions.TaskDelete));
    }

    [Fact]
    public async Task The_owner_and_admins_act_without_a_member_row()
    {
        var owner = await _factory.SignedInAsync("founder", roleIds: []);
        var projectId = await ProjectAsync(await _factory.IdOfAsync("founder"), "RANA");
        var admin = await _factory.SignedInAsync("boss", isAdmin: true, roleIds: []);

        Assert.Equal(Allowed, await owner.JudgeAsync(projectId, ProjectActions.ProjectUpdate));
        Assert.Equal(Allowed, await admin.JudgeAsync(projectId, ProjectActions.ProjectUpdate));
    }

    [Fact]
    public async Task A_trashed_project_is_denied_to_those_who_can_restore_and_hidden_from_others()
    {
        var owner = await _factory.SignedInAsync("founder", roleIds: []);
        var projectId = await ProjectAsync(await _factory.IdOfAsync("founder"), "RANA", inTrash: true);
        var writer = await ProjectRoleAsync(projectId, "writer", ProjectActions.TaskCreate);
        var member = await _factory.SignedInAsync("member", roleIds: []);
        await JoinAsync(projectId, await _factory.IdOfAsync("member"), roleIds: [writer]);
        var admin = await _factory.SignedInAsync("boss", isAdmin: true, roleIds: []);

        Assert.Equal(Denied, await owner.JudgeAsync(projectId, ProjectActions.TaskCreate));
        Assert.Equal(Denied, await admin.JudgeAsync(projectId, ProjectActions.TaskCreate));
        Assert.Equal(None, await member.JudgeAsync(projectId, ProjectActions.TaskCreate));
    }

    [Fact]
    public async Task Leaving_a_project_drops_its_roles_so_rejoining_starts_with_none()
    {
        var (_, projectId) = await OwnedProjectAsync();
        var writer = await ProjectRoleAsync(projectId, "writer", ProjectActions.TaskCreate);
        var member = await _factory.SignedInAsync("member", roleIds: []);
        var memberId = await _factory.IdOfAsync("member");
        await JoinAsync(projectId, memberId, roleIds: [writer]);

        await _factory.WithDbAsync(db => db.ProjectMembers.Remove(db.ProjectMembers.Single(m => m.UserId == memberId)));
        Assert.Equal(0, await _factory.QueryDbAsync(db => db.ProjectMemberRoles.Count()));
        await JoinAsync(projectId, memberId);

        Assert.Equal(Denied, await member.JudgeAsync(projectId, ProjectActions.TaskCreate));
    }

    [Fact]
    public async Task A_member_role_cannot_point_at_a_role_of_another_project()
    {
        var (ownerId, projectId) = await OwnedProjectAsync();
        var otherProjectId = await ProjectAsync(ownerId, "OTHER");
        var otherRole = await ProjectRoleAsync(otherProjectId, "writer", ProjectActions.TaskCreate);
        var memberId = (await _factory.CreateUserAsync("member", PermissionTestKit.Password, roleIds: [])).User.Id;
        await JoinAsync(projectId, memberId);

        await Assert.ThrowsAsync<DbUpdateException>(() => _factory.WithDbAsync(db =>
            db.ProjectMemberRoles.Add(new ProjectMemberRole { ProjectId = projectId, UserId = memberId, RoleId = otherRole })));
    }
}
