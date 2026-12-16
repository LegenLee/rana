using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Rana.Api.Features.Audit;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.ProjectTestKit;

namespace Rana.Api.Tests;

/// <summary>
/// 프로젝트 기능에서 여러 번 쓰는 경로는 바꾸는 일과 기록이 함께 남거나 함께 없다 (.claude/rules/01_database.md).
/// 중간 실패를 주입해 앞서 쓴 것도 되돌려지는지 본다. Serializable로 묶은 경로는 다시 해도 기록이 하나인지 본다.
/// </summary>
public sealed class ProjectAuditIntegrityTests
{
    /// <summary>founder가 RANA를 만들고, member를 writer 역할과 FE 태그와 함께 넣는다.</summary>
    private static async Task<(HttpClient Owner, Guid ProjectId, Guid MemberId, Guid RoleId, Guid TagId)> SetUpAsync(RanaApiFactory factory)
    {
        var owner = await factory.SignedInAsync("founder");
        await factory.SignedInAsync("member");
        var memberId = await factory.IdOfAsync("member");
        var project = await owner.CreateProjectAsync("RANA");
        var role = await owner.CreateProjectRoleAsync(project.Id, "writer", ProjectActions.TaskCreate);
        var tag = await owner.CreateMemberTagAsync(project.Id, "FE");
        await owner.AddMemberAsync(project.Id, memberId, [role.Id]);
        (await owner.PostAsync($"{Members(project.Id)}/{memberId}/member-tags/{tag.Id}", null)).EnsureSuccessStatusCode();
        return (owner, project.Id, memberId, role.Id, tag.Id);
    }

    private static RanaApiFactory Failing(IInterceptor interceptor) => new(services: With(interceptor));

    [Fact]
    public async Task A_project_is_created_with_all_its_defaults_or_not_at_all()
    {
        var failure = new FailAddingInterceptor<TaskItemStatus> { Armed = false };
        using var factory = Failing(failure);
        var owner = await factory.SignedInAsync("founder");
        failure.Armed = true;

        var response = await owner.PostAsJsonAsync(Projects, new { key = "RANA", name = "라나" });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal((0, 0, 0), await factory.QueryDbAsync(db => (db.Projects.Count(), db.ProjectMembers.Count(), db.ProjectRoles.Count())));
        Assert.Empty(await factory.LogsAsync(AuditEvents.ProjectCreated));
    }

    [Fact]
    public async Task Moving_to_the_trash_is_undone_when_its_record_fails()
    {
        using var factory = Failing(new FailAuditInterceptor(AuditEvents.ProjectDeleted));
        var (owner, projectId, _, _, _) = await SetUpAsync(factory);

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.DeleteAsync($"{Projects}/{projectId}")).StatusCode);

        Assert.Null((await owner.ProjectAsync(projectId)).DeletedAt);
    }

    [Fact]
    public async Task Restoring_is_undone_when_its_record_fails()
    {
        using var factory = Failing(new FailAuditInterceptor(AuditEvents.ProjectRestored));
        var (owner, projectId, _, _, _) = await SetUpAsync(factory);
        (await owner.DeleteAsync($"{Projects}/{projectId}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.PostAsync($"{Projects}/{projectId}/restore", null)).StatusCode);

        Assert.NotNull((await owner.ProjectAsync(projectId)).DeletedAt);
    }

    [Fact]
    public async Task Purging_is_undone_when_its_record_fails()
    {
        using var factory = Failing(new FailAuditInterceptor(AuditEvents.ProjectPurged));
        var (owner, projectId, memberId, _, _) = await SetUpAsync(factory);
        (await owner.DeleteAsync($"{Projects}/{projectId}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.DeleteAsync($"{Projects}/{projectId}/permanent")).StatusCode);

        Assert.Equal((1, 2, 1), await factory.QueryDbAsync(db => (db.Projects.Count(), db.ProjectMembers.Count(), db.ProjectMemberRoles.Count(mr => mr.UserId == memberId))));
    }

    [Fact]
    public async Task Handing_over_ownership_is_undone_when_its_record_fails()
    {
        using var factory = Failing(new FailAuditInterceptor(AuditEvents.ProjectOwnerChanged));
        var (owner, projectId, memberId, _, _) = await SetUpAsync(factory);
        var ownerId = await factory.IdOfAsync("founder");

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = memberId })).StatusCode);

        Assert.Equal(ownerId, (await owner.ProjectAsync(projectId)).Owner.Id);
        Assert.False(Assert.Single(await owner.MembersAsync(projectId), m => m.User.Id == ownerId).IsProjectAdmin);
    }

    [Fact]
    public async Task A_retried_hand_over_is_recorded_once()
    {
        using var factory = Failing(new SerializationFailureOnceInterceptor(AuditEvents.ProjectOwnerChanged));
        var (owner, projectId, memberId, _, _) = await SetUpAsync(factory);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = memberId })).StatusCode);

        Assert.Single(await factory.LogsAsync(AuditEvents.ProjectOwnerChanged));
        Assert.Equal(memberId, (await owner.ProjectAsync(projectId)).Owner.Id);
    }

    [Fact]
    public async Task Adding_a_member_is_undone_with_its_roles_when_its_record_fails()
    {
        using var factory = Failing(new FailAuditInterceptor(AuditEvents.ProjectMemberAdded));
        var owner = await factory.SignedInAsync("founder");
        await factory.SignedInAsync("member");
        var memberId = await factory.IdOfAsync("member");
        var project = await owner.CreateProjectAsync("RANA");
        var role = (await owner.ProjectRolesAsync(project.Id))[0];

        var response = await owner.PostAsJsonAsync(Members(project.Id), new { userId = memberId, roleIds = new[] { role.Id } });

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal((0, 0), await factory.QueryDbAsync(db => (db.ProjectMembers.Count(m => m.UserId == memberId), db.ProjectMemberRoles.Count())));
    }

    [Fact]
    public async Task Removing_a_member_is_undone_with_its_roles_and_tags_when_its_record_fails()
    {
        using var factory = Failing(new FailAuditInterceptor(AuditEvents.ProjectMemberRemoved));
        var (owner, projectId, memberId, roleId, tagId) = await SetUpAsync(factory);

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.DeleteAsync($"{Members(projectId)}/{memberId}")).StatusCode);

        var member = Assert.Single(await owner.MembersAsync(projectId), m => m.User.Id == memberId);
        Assert.Equal([roleId], member.Roles.Select(r => r.Id));
        Assert.Equal([tagId], member.Tags.Select(t => t.Id));
    }

    [Fact]
    public async Task A_retried_removal_is_recorded_once()
    {
        using var factory = Failing(new SerializationFailureOnceInterceptor(AuditEvents.ProjectMemberRemoved));
        var (owner, projectId, memberId, _, _) = await SetUpAsync(factory);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Members(projectId)}/{memberId}")).StatusCode);

        Assert.Single(await factory.LogsAsync(AuditEvents.ProjectMemberRemoved));
        Assert.DoesNotContain(await owner.MembersAsync(projectId), m => m.User.Id == memberId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Appointing_or_dismissing_is_undone_when_its_record_fails(bool appoint)
    {
        var failure = new FailAuditInterceptor(appoint ? AuditEvents.ProjectAdminAppointed : AuditEvents.ProjectAdminDismissed) { Armed = false };
        using var factory = Failing(failure);
        var (owner, projectId, memberId, _, _) = await SetUpAsync(factory);
        if (!appoint)
        {
            (await owner.PutAsync($"{Members(projectId)}/{memberId}/admin", null)).EnsureSuccessStatusCode();
        }

        failure.Armed = true;
        var path = $"{Members(projectId)}/{memberId}/admin";
        var response = appoint ? await owner.PutAsync(path, null) : await owner.DeleteAsync(path);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(!appoint, Assert.Single(await owner.MembersAsync(projectId), m => m.User.Id == memberId).IsProjectAdmin);
    }

    [Fact]
    public async Task Deleting_a_project_role_is_undone_with_its_assignments_when_a_record_fails()
    {
        using var factory = Failing(new FailAuditInterceptor(AuditEvents.ProjectRoleUnassigned));
        var (owner, projectId, memberId, roleId, _) = await SetUpAsync(factory);

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.DeleteAsync($"{ProjectRoles(projectId)}/{roleId}")).StatusCode);

        Assert.Contains(await owner.ProjectRolesAsync(projectId), r => r.Id == roleId);
        Assert.Equal([roleId], Assert.Single(await owner.MembersAsync(projectId), m => m.User.Id == memberId).Roles.Select(r => r.Id));
        Assert.Empty(await factory.LogsAsync(AuditEvents.ProjectRoleDeleted));
    }

    [Fact]
    public async Task A_retried_project_role_deletion_is_recorded_once()
    {
        using var factory = Failing(new SerializationFailureOnceInterceptor(AuditEvents.ProjectRoleDeleted));
        var (owner, projectId, _, roleId, _) = await SetUpAsync(factory);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{ProjectRoles(projectId)}/{roleId}")).StatusCode);

        Assert.Single(await factory.LogsAsync(AuditEvents.ProjectRoleDeleted));
        Assert.Single(await factory.LogsAsync(AuditEvents.ProjectRoleUnassigned), l => DetailsOf(l).GetProperty("cause").GetString() == "role_deleted");
    }

    [Fact]
    public async Task Deleting_a_member_tag_is_undone_with_its_assignments_when_its_record_fails()
    {
        using var factory = Failing(new FailAuditInterceptor(AuditEvents.MemberTagDeleted));
        var (owner, projectId, memberId, _, tagId) = await SetUpAsync(factory);

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.DeleteAsync($"{MemberTags(projectId)}/{tagId}")).StatusCode);

        Assert.Equal([tagId], Assert.Single(await owner.MembersAsync(projectId), m => m.User.Id == memberId).Tags.Select(t => t.Id));
    }
}
