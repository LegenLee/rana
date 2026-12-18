using System.Net;
using System.Net.Http.Json;
using Rana.Api.Features.Audit;
using Rana.Api.Features.ProjectRoles;
using Rana.Core.Permissions;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.ProjectTestKit;

namespace Rana.Api.Tests;

/// <summary>구성원 넣고 빼기, 프로젝트 관리자, 프로젝트 역할과 그 배정, 구성원 태그.</summary>
public sealed class ProjectMemberTests : IDisposable
{
    private readonly RanaApiFactory _factory = new(services: PermissionTestEndpoints.Register);

    public void Dispose() => _factory.Dispose();

    /// <summary>founder가 RANA를 만들고, member를 역할 없이 넣는다.</summary>
    private async Task<(HttpClient Owner, HttpClient Member, Guid ProjectId, Guid MemberId)> ProjectWithMemberAsync()
    {
        var owner = await _factory.SignedInAsync("founder");
        var member = await _factory.SignedInAsync("member");
        var memberId = await _factory.IdOfAsync("member");
        var project = await owner.CreateProjectAsync("RANA");
        await owner.AddMemberAsync(project.Id, memberId);
        return (owner, member, project.Id, memberId);
    }

    // ── 구성원 ──

    [Fact]
    public async Task Members_join_with_roles_of_that_project()
    {
        var owner = await _factory.SignedInAsync("founder");
        var member = await _factory.SignedInAsync("member");
        var memberId = await _factory.IdOfAsync("member");
        var project = await owner.CreateProjectAsync("RANA");
        var writer = await owner.CreateProjectRoleAsync(project.Id, "writer", ProjectActions.TaskCreate);

        var added = await owner.AddMemberAsync(project.Id, memberId, [writer.Id, writer.Id]);

        Assert.Equal((memberId, false, false), (added.User.Id, added.IsOwner, added.IsProjectAdmin));
        Assert.Equal([writer.Id], added.Roles.Select(r => r.Id));
        Assert.Equal(ProjectAccess.Allowed, await member.JudgeAsync(project.Id, ProjectActions.TaskCreate));
        Assert.Equal(ProjectAccess.Denied, await member.JudgeAsync(project.Id, ProjectActions.TaskDelete));
        var log = Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectMemberAdded));
        Assert.Equal((AuditTargets.User, memberId, project.Id), (log.TargetType, log.TargetId, log.ProjectId));
        var assigned = DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectRoleAssigned)));
        Assert.Equal((writer.Id, "added"), (assigned.GetProperty("roleId").GetGuid(), assigned.GetProperty("cause").GetString()));
    }

    /// <summary>권한이 생기고 없어지는 일은 구성원 넣기와 빼기로 일어나도 역할마다, 프로젝트 관리자 여부마다 그 사건으로 남는다.</summary>
    [Fact]
    public async Task Joining_and_leaving_record_each_role_and_project_admin_as_its_own_event()
    {
        var owner = await _factory.SignedInAsync("founder");
        var member = await _factory.SignedInAsync("member");
        var memberId = await _factory.IdOfAsync("member");
        var project = await owner.CreateProjectAsync("RANA");
        var roles = await owner.ProjectRolesAsync(project.Id);
        var tag = await owner.CreateMemberTagAsync(project.Id, "FE");

        await owner.AddMemberAsync(project.Id, memberId, [.. roles.Select(r => r.Id)], isProjectAdmin: true);
        (await owner.PostAsync($"{Members(project.Id)}/{memberId}/member-tags/{tag.Id}", null)).EnsureSuccessStatusCode();
        (await member.DeleteAsync($"{Members(project.Id)}/{memberId}")).EnsureSuccessStatusCode();

        Assert.Equal(["key"], DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectMemberAdded))).EnumerateObject().Select(p => p.Name));
        static (Guid, string?) RoleAndCause(Rana.Core.Entities.AuditLog log) => (DetailsOf(log).GetProperty("roleId").GetGuid(), DetailsOf(log).GetProperty("cause").GetString());
        Assert.Equal(roles.Select(r => (r.Id, (string?)"added")).Order(), (await _factory.LogsAsync(AuditEvents.ProjectRoleAssigned)).Select(RoleAndCause).Order());
        Assert.Equal(roles.Select(r => (r.Id, (string?)"left")).Order(), (await _factory.LogsAsync(AuditEvents.ProjectRoleUnassigned)).Select(RoleAndCause).Order());
        Assert.Equal("added", DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectAdminAppointed))).GetProperty("cause").GetString());
        Assert.Equal("left", DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectAdminDismissed))).GetProperty("cause").GetString());
        var removed = DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectMemberRemoved)));
        Assert.Equal(("left", 1), (removed.GetProperty("cause").GetString(), removed.GetProperty("tags").GetInt32()));
        var projectLogs = (await _factory.LogsAsync()).Where(l => l.Event.StartsWith("project", StringComparison.Ordinal) || l.Event.StartsWith("member_tag", StringComparison.Ordinal));
        Assert.All(projectLogs, log => Assert.Equal(project.Id, log.ProjectId));
    }

    /// <summary>역할과 태그가 아무리 많아도 구성원 빼기의 기록이 길이 상한을 넘지 않는다 (목록을 한 기록에 담지 않는다).</summary>
    [Fact]
    public async Task A_member_with_many_roles_and_tags_can_still_be_removed()
    {
        var (owner, _, projectId, memberId) = await ProjectWithMemberAsync();
        await _factory.WithDbAsync(db =>
        {
            for (var i = 0; i < 60; i++)
            {
                var name = $"{i:D2}{new string('가', 62)}";
                var role = new Rana.Core.Entities.ProjectRole { ProjectId = projectId, Name = name, NormalizedName = name };
                var tag = new Rana.Core.Entities.ProjectMemberTag { ProjectId = projectId, Name = name, NormalizedName = name, CreatedAt = DateTime.UtcNow };
                db.AddRange(role, tag);
                db.Add(new Rana.Core.Entities.ProjectMemberRole { ProjectId = projectId, UserId = memberId, RoleId = role.Id });
                db.Add(new Rana.Core.Entities.ProjectMemberTagAssignment { ProjectId = projectId, UserId = memberId, TagId = tag.Id });
            }
        });

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Members(projectId)}/{memberId}")).StatusCode);

        Assert.Equal(60, (await _factory.LogsAsync(AuditEvents.ProjectRoleUnassigned)).Count);
        Assert.Equal(60, DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectMemberRemoved))).GetProperty("tags").GetInt32());
    }

    [Fact]
    public async Task Adding_checks_the_manager_the_person_and_the_roles()
    {
        var (owner, member, projectId, memberId) = await ProjectWithMemberAsync();
        var other = await owner.CreateProjectAsync("OTHER");
        var foreignRole = (await owner.ProjectRolesAsync(other.Id))[0];
        var outsider = await _factory.SignedInAsync("outsider");
        var outsiderId = await _factory.IdOfAsync("outsider");
        await _factory.CreateUserAsync("gone", PermissionTestKit.Password);
        var goneId = await _factory.IdOfAsync("gone");
        await _factory.WithDbAsync(db => db.Users.Single(u => u.Id == goneId).DeletedAt = DateTime.UtcNow);

        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.PostAsJsonAsync(Members(projectId), new { userId = outsiderId }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "project_not_found"), await outsider.PostAsJsonAsync(Members(projectId), new { userId = outsiderId }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), await owner.PostAsJsonAsync(Members(projectId), new { userId = Guid.CreateVersion7() }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), await owner.PostAsJsonAsync(Members(projectId), new { userId = goneId }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "project_member_exists"), await owner.PostAsJsonAsync(Members(projectId), new { userId = memberId }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "role_unknown"), await owner.PostAsJsonAsync(Members(projectId), new { userId = outsiderId, roleIds = new[] { foreignRole.Id } }).OutcomeAsync());

        Assert.Equal(2, (await owner.MembersAsync(projectId)).Length);
    }

    [Fact]
    public async Task Managers_remove_members_and_anyone_but_the_owner_leaves()
    {
        var (owner, member, projectId, memberId) = await ProjectWithMemberAsync();
        var ownerId = await _factory.IdOfAsync("founder");
        var other = await _factory.SignedInAsync("other");
        var otherId = await _factory.IdOfAsync("other");
        var writer = await owner.CreateProjectRoleAsync(projectId, "writer", ProjectActions.TaskCreate);
        var tag = await owner.CreateMemberTagAsync(projectId, "FE");
        await owner.AddMemberAsync(projectId, otherId, [writer.Id]);
        (await owner.PostAsync($"{Members(projectId)}/{otherId}/member-tags/{tag.Id}", null)).EnsureSuccessStatusCode();

        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.DeleteAsync($"{Members(projectId)}/{otherId}").OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "project_owner_cannot_leave"), await owner.DeleteAsync($"{Members(projectId)}/{ownerId}").OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "project_member_not_found"), await owner.DeleteAsync($"{Members(projectId)}/{Guid.CreateVersion7()}").OutcomeAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Members(projectId)}/{otherId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.DeleteAsync($"{Members(projectId)}/{memberId}")).StatusCode);

        Assert.Equal([ownerId], (await owner.MembersAsync(projectId)).Select(m => m.User.Id));
        Assert.Equal((HttpStatusCode.NotFound, "project_not_found"), await other.GetAsync($"{Projects}/{projectId}").OutcomeAsync());
        Assert.Equal(0, await _factory.QueryDbAsync(db => db.ProjectMemberRoles.Count(mr => mr.UserId == otherId) + db.ProjectMemberTagAssignments.Count(a => a.UserId == otherId)));
        var logs = await _factory.LogsAsync(AuditEvents.ProjectMemberRemoved);
        var removed = DetailsOf(Assert.Single(logs, l => l.TargetId == otherId));
        Assert.Equal(("removed", 1), (removed.GetProperty("cause").GetString(), removed.GetProperty("tags").GetInt32()));
        var lost = DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectRoleUnassigned), l => l.TargetId == otherId));
        Assert.Equal(("writer", "removed"), (lost.GetProperty("roleName").GetString(), lost.GetProperty("cause").GetString()));
        Assert.Equal("left", DetailsOf(Assert.Single(logs, l => l.TargetId == memberId)).GetProperty("cause").GetString());
    }

    [Fact]
    public async Task Deleted_users_stay_in_the_member_list_and_can_still_be_removed()
    {
        var (owner, _, projectId, memberId) = await ProjectWithMemberAsync();
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);
        (await admin.DeleteAsync($"/api/v1/admin/users/{memberId}")).EnsureSuccessStatusCode();
        var viewer = (await owner.ProjectRolesAsync(projectId))[0];

        Assert.True(Assert.Single(await owner.MembersAsync(projectId), m => m.User.Id == memberId).User.IsDeleted);
        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), await owner.PutAsync($"{Members(projectId)}/{memberId}/admin", null).OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "user_not_found"), await owner.PostAsync($"{Members(projectId)}/{memberId}/roles/{viewer.Id}", null).OutcomeAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Members(projectId)}/{memberId}/roles/{viewer.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Members(projectId)}/{memberId}")).StatusCode);
    }

    // ── 프로젝트 관리자 ──

    [Fact]
    public async Task Appointed_project_admins_manage_and_appointing_is_idempotent()
    {
        var (owner, member, projectId, memberId) = await ProjectWithMemberAsync();
        var ownerId = await _factory.IdOfAsync("founder");
        await _factory.SignedInAsync("other");
        var otherId = await _factory.IdOfAsync("other");

        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.PutAsync($"{Members(projectId)}/{memberId}/admin", null).OutcomeAsync());
        (await owner.PutAsync($"{Members(projectId)}/{memberId}/admin", null)).EnsureSuccessStatusCode();
        (await owner.PutAsync($"{Members(projectId)}/{memberId}/admin", null)).EnsureSuccessStatusCode();

        Assert.True((await member.ProjectAsync(projectId)).Me.CanManage);
        await member.AddMemberAsync(projectId, otherId);
        Assert.Equal((HttpStatusCode.Conflict, "project_owner_always_admin"), await member.DeleteAsync($"{Members(projectId)}/{ownerId}/admin").OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "project_member_not_found"), await owner.PutAsync($"{Members(projectId)}/{Guid.CreateVersion7()}/admin", null).OutcomeAsync());

        (await owner.DeleteAsync($"{Members(projectId)}/{memberId}/admin")).EnsureSuccessStatusCode();
        (await owner.DeleteAsync($"{Members(projectId)}/{memberId}/admin")).EnsureSuccessStatusCode();

        Assert.False((await member.ProjectAsync(projectId)).Me.CanManage);
        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.DeleteAsync($"{Members(projectId)}/{otherId}").OutcomeAsync());
        var appointed = Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectAdminAppointed));
        Assert.Equal((memberId, projectId, "RANA", "appointed"), (appointed.TargetId, appointed.ProjectId, DetailsOf(appointed).GetProperty("key").GetString(), DetailsOf(appointed).GetProperty("cause").GetString()));
        Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectAdminDismissed));
    }

    // ── 프로젝트 역할 ──

    [Fact]
    public async Task Only_managers_manage_project_roles_and_members_read_them()
    {
        var (owner, member, projectId, _) = await ProjectWithMemberAsync();

        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.PostAsJsonAsync(ProjectRoles(projectId), new { name = "x" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "action_wrong_scope"), await owner.PostAsJsonAsync(ProjectRoles(projectId), new { name = "x", actions = new[] { SystemActions.ProjectCreate.Key } }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "action_unknown"), await owner.PostAsJsonAsync(ProjectRoles(projectId), new { name = "x", actions = new[] { "task.fly" } }).OutcomeAsync());

        var role = await owner.CreateProjectRoleAsync(projectId, "writer", ProjectActions.TagCreate, ProjectActions.TaskCreate);
        Assert.Equal([ProjectActions.TaskCreate.Key, ProjectActions.TagCreate.Key], role.Actions);
        Assert.Equal((HttpStatusCode.Conflict, "role_name_taken"), await owner.PostAsJsonAsync(ProjectRoles(projectId), new { name = "WRITER" }).OutcomeAsync());
        Assert.Equal(3, (await member.ProjectRolesAsync(projectId)).Length);
        Assert.Equal("writer", (await member.GetFromJsonAsync<ProjectRoleResponse>($"{ProjectRoles(projectId)}/{role.Id}", TestHttp.Json))!.Name);

        // 다른 프로젝트에는 같은 이름이 있어도 된다.
        var other = await owner.CreateProjectAsync("OTHER");
        await owner.CreateProjectRoleAsync(other.Id, "writer");
        Assert.Equal((HttpStatusCode.NotFound, "role_not_found"), await member.GetAsync($"{ProjectRoles(projectId)}/{(await owner.ProjectRolesAsync(other.Id))[0].Id}").OutcomeAsync());

        var patched = await owner.PatchAsJsonAsync($"{ProjectRoles(projectId)}/{role.Id}", new { version = role.Version, name = "authors", actions = new[] { ProjectActions.TaskDelete.Key } });
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "role_changed"), await owner.PatchAsJsonAsync($"{ProjectRoles(projectId)}/{role.Id}", new { version = role.Version, name = "late" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.PatchAsJsonAsync($"{ProjectRoles(projectId)}/{role.Id}", new { version = role.Version + 1, name = "x" }).OutcomeAsync());

        var created = Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectRoleCreated), l => l.TargetId == role.Id);
        Assert.Equal((AuditTargets.ProjectRole, projectId), (created.TargetType, created.ProjectId));
        var changes = DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectRoleUpdated))).GetProperty("changes");
        Assert.Equal("authors", changes.GetProperty("name").GetProperty("after").GetString());
    }

    [Fact]
    public async Task Assigning_project_roles_is_idempotent_and_recorded()
    {
        var (owner, member, projectId, memberId) = await ProjectWithMemberAsync();
        var writer = await owner.CreateProjectRoleAsync(projectId, "writer", ProjectActions.TaskCreate);
        var other = await owner.CreateProjectAsync("OTHER");
        var foreignRole = (await owner.ProjectRolesAsync(other.Id))[0];
        var path = $"{Members(projectId)}/{memberId}/roles/{writer.Id}";

        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.PostAsync(path, null).OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "role_not_found"), await owner.PostAsync($"{Members(projectId)}/{memberId}/roles/{foreignRole.Id}", null).OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "project_member_not_found"), await owner.PostAsync($"{Members(other.Id)}/{memberId}/roles/{foreignRole.Id}", null).OutcomeAsync());

        (await owner.PostAsync(path, null)).EnsureSuccessStatusCode();
        (await owner.PostAsync(path, null)).EnsureSuccessStatusCode();
        Assert.Equal(ProjectAccess.Allowed, await member.JudgeAsync(projectId, ProjectActions.TaskCreate));
        (await owner.DeleteAsync(path)).EnsureSuccessStatusCode();
        (await owner.DeleteAsync(path)).EnsureSuccessStatusCode();
        Assert.Equal(ProjectAccess.Denied, await member.JudgeAsync(projectId, ProjectActions.TaskCreate));

        var assigned = Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectRoleAssigned));
        Assert.Equal((memberId, projectId, "assigned"), (assigned.TargetId, assigned.ProjectId, DetailsOf(assigned).GetProperty("cause").GetString()));
        Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectRoleUnassigned));
    }

    /// <summary>역할을 지우면 가졌던 사람마다 배정 해제가 남는다. 삭제된 사용자도 배정이 남아 있었으므로 함께 남는다.</summary>
    [Fact]
    public async Task Deleting_a_project_role_records_everyone_who_loses_it()
    {
        var (owner, member, projectId, memberId) = await ProjectWithMemberAsync();
        var writer = await owner.CreateProjectRoleAsync(projectId, "writer", ProjectActions.TaskCreate);
        await _factory.CreateUserAsync("gone", PermissionTestKit.Password);
        var goneId = await _factory.IdOfAsync("gone");
        await owner.AddMemberAsync(projectId, goneId, [writer.Id]);
        (await owner.PostAsync($"{Members(projectId)}/{memberId}/roles/{writer.Id}", null)).EnsureSuccessStatusCode();
        await _factory.WithDbAsync(db => db.Users.Single(u => u.Id == goneId).DeletedAt = DateTime.UtcNow);

        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.DeleteAsync($"{ProjectRoles(projectId)}/{writer.Id}").OutcomeAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{ProjectRoles(projectId)}/{writer.Id}")).StatusCode);

        Assert.Equal(ProjectAccess.Denied, await member.JudgeAsync(projectId, ProjectActions.TaskCreate));
        Assert.Equal(2, DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectRoleDeleted))).GetProperty("unassignedFrom").GetInt32());
        var lost = (await _factory.LogsAsync(AuditEvents.ProjectRoleUnassigned)).Where(l => DetailsOf(l).GetProperty("cause").GetString() == "role_deleted").Select(l => l.TargetId!.Value).Order();
        Assert.Equal(new[] { memberId, goneId }.Order(), lost);
        Assert.Equal((HttpStatusCode.NotFound, "role_not_found"), await owner.DeleteAsync($"{ProjectRoles(projectId)}/{writer.Id}").OutcomeAsync());
    }

    // ── 구성원 태그 ──

    [Fact]
    public async Task Member_tags_follow_their_own_actions_and_managers_rename_and_delete_them()
    {
        var (owner, member, projectId, memberId) = await ProjectWithMemberAsync();
        var ownerId = await _factory.IdOfAsync("founder");

        Assert.Equal((HttpStatusCode.Forbidden, "permission_denied"), await member.PostAsJsonAsync(MemberTags(projectId), new { name = "FE" }).OutcomeAsync());
        var tagger = await owner.CreateProjectRoleAsync(projectId, "tagger", ProjectActions.MemberTagCreate, ProjectActions.MemberTagAssign);
        (await owner.PostAsync($"{Members(projectId)}/{memberId}/roles/{tagger.Id}", null)).EnsureSuccessStatusCode();

        var tag = await member.CreateMemberTagAsync(projectId, " FE ", "#3B82F6");
        Assert.Equal(("FE", "#3b82f6"), (tag.Name, tag.Color));
        Assert.Equal((HttpStatusCode.Conflict, "member_tag_name_taken"), await member.PostAsJsonAsync(MemberTags(projectId), new { name = "fe" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "color_invalid"), await member.PostAsJsonAsync(MemberTags(projectId), new { name = "BE", color = "blue" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "member_tag_name_empty"), await member.PostAsJsonAsync(MemberTags(projectId), new { name = " " }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "member_tag_name_too_long"), await member.PostAsJsonAsync(MemberTags(projectId), new { name = new string('가', 65) }).OutcomeAsync());

        var assign = $"{Members(projectId)}/{ownerId}/member-tags/{tag.Id}";
        (await member.PostAsync(assign, null)).EnsureSuccessStatusCode();
        (await member.PostAsync(assign, null)).EnsureSuccessStatusCode();
        Assert.Equal(["FE"], Assert.Single(await member.MembersAsync(projectId), m => m.User.Id == ownerId).Tags.Select(t => t.Name));

        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.PatchAsJsonAsync($"{MemberTags(projectId)}/{tag.Id}", new { name = "Frontend" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.DeleteAsync($"{MemberTags(projectId)}/{tag.Id}").OutcomeAsync());
        (await owner.PatchAsJsonAsync($"{MemberTags(projectId)}/{tag.Id}", new { name = "Frontend", color = (string?)null })).EnsureSuccessStatusCode();
        Assert.Equal(("Frontend", null), Assert.Single(await member.MembersAsync(projectId), m => m.User.Id == ownerId).Tags.Select(t => (t.Name, t.Color)).Single());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{MemberTags(projectId)}/{tag.Id}")).StatusCode);
        Assert.Empty(Assert.Single(await member.MembersAsync(projectId), m => m.User.Id == ownerId).Tags);
        Assert.Equal((HttpStatusCode.NotFound, "member_tag_not_found"), await member.PostAsync(assign, null).OutcomeAsync());

        Assert.Single(await _factory.LogsAsync(AuditEvents.MemberTagCreated));
        var assigned = Assert.Single(await _factory.LogsAsync(AuditEvents.MemberTagAssigned));
        Assert.Equal((AuditTargets.User, ownerId, "FE"), (assigned.TargetType, assigned.TargetId, DetailsOf(assigned).GetProperty("tagName").GetString()));
        Assert.Single(await _factory.LogsAsync(AuditEvents.MemberTagUpdated));
        Assert.Equal(1, DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.MemberTagDeleted))).GetProperty("unassignedFrom").GetInt32());
    }

    /// <summary>넣은 것을 확정한 직후 다른 요청이 그 사람을 빼도, 넣은 요청은 넣은 구성원으로 답한다.</summary>
    [Fact]
    public async Task Adding_a_member_answers_with_the_member_even_if_they_are_removed_right_away()
    {
        var remove = new RunAfterCommitInterceptor();
        using var factory = new RanaApiFactory(services: With(remove));
        var owner = await factory.SignedInAsync("founder");
        await factory.SignedInAsync("member");
        var memberId = await factory.IdOfAsync("member");
        var project = await owner.CreateProjectAsync("RANA");

        remove.Work = async () => (await owner.DeleteAsync($"{Members(project.Id)}/{memberId}")).EnsureSuccessStatusCode();
        var added = await owner.AddMemberAsync(project.Id, memberId);

        Assert.Null(remove.Work);
        Assert.Equal(memberId, added.User.Id);
        Assert.DoesNotContain(await owner.MembersAsync(project.Id), m => m.User.Id == memberId);
    }

    [Fact]
    public async Task Removing_a_member_tag_needs_the_assign_action_and_is_idempotent()
    {
        var (owner, member, projectId, memberId) = await ProjectWithMemberAsync();
        var tag = await owner.CreateMemberTagAsync(projectId, "BE");
        var path = $"{Members(projectId)}/{memberId}/member-tags/{tag.Id}";
        (await owner.PostAsync(path, null)).EnsureSuccessStatusCode();

        Assert.Equal((HttpStatusCode.Forbidden, "permission_denied"), await member.DeleteAsync(path).OutcomeAsync());
        Assert.Equal(["BE"], (await member.GetFromJsonAsync<Rana.Api.Features.MemberTags.MemberTagListResponse>(MemberTags(projectId), TestHttp.Json))!.Tags.Select(t => t.Name));
        (await owner.DeleteAsync(path)).EnsureSuccessStatusCode();
        (await owner.DeleteAsync(path)).EnsureSuccessStatusCode();

        Assert.Single(await _factory.LogsAsync(AuditEvents.MemberTagUnassigned));
    }
}
