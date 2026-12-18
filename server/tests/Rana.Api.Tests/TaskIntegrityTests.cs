using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Projects;
using Rana.Api.Features.Tasks;
using Rana.Core.Entities;
using Rana.Data;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.ProjectTestKit;
using static Rana.Api.Tests.TaskTestKit;

namespace Rana.Api.Tests;

/// <summary>
/// 작업 기능에서 여러 번 쓰는 경로는 바꾸는 일과 기록이 함께 남거나 함께 없다 (.claude/rules/01_database.md).
/// 중간 실패를 주입해 앞서 쓴 것도 되돌려지는지, 권한을 본 뒤 잠그기 전에 바뀐 것을 다시 보는지 시험한다.
/// </summary>
public sealed class TaskIntegrityTests
{
    private static RanaApiFactory With(IInterceptor interceptor) => new(services: AuditTestKit.With(interceptor));

    // ── 중간 실패 ──

    [Fact]
    public async Task A_task_that_fails_to_save_uses_up_no_number()
    {
        var failure = new FailAddingInterceptor<TaskHistory>();
        using var factory = With(failure);
        var (owner, _, projectId, _) = await factory.ProjectWithMemberAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.PostAsJsonAsync(ProjectTasks(projectId), new { title = "하나" })).StatusCode);

        Assert.Equal((0, 0), await factory.QueryDbAsync(db => (db.Tasks.Count(), db.Projects.Single().LastTaskNumber)));
        failure.Armed = false;
        Assert.Equal("RANA-1", (await owner.CreateTaskAsync(projectId, "하나")).Number);
    }

    [Fact]
    public async Task Changes_are_undone_when_their_history_fails()
    {
        var failure = new FailAddingInterceptor<TaskHistory> { Armed = false };
        using var factory = With(failure);
        var (owner, _, projectId, _) = await factory.ProjectWithMemberAsync();
        var (todo, _, done) = await owner.DefaultStatusesAsync(projectId);
        var tag = await owner.CreateTagAsync(projectId, "bug");
        var task = await owner.CreateTaskAsync(projectId, "하나");
        var trashed = await owner.CreateTaskAsync(projectId, "버린 것");
        (await owner.DeleteAsync($"{Tasks}/{trashed.Id}")).EnsureSuccessStatusCode();
        failure.Armed = true;

        HttpStatusCode[] outcomes =
        [
            (await owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, title = "새 제목" })).StatusCode,
            (await owner.PutAsJsonAsync(Position(task.Id), new { statusId = done })).StatusCode,
            (await owner.PostAsync($"{Tasks}/{task.Id}/tags/{tag.Id}", null)).StatusCode,
            (await owner.DeleteAsync($"{Tasks}/{task.Id}")).StatusCode,
            (await owner.PostAsync($"{Tasks}/{trashed.Id}/restore", null)).StatusCode,
        ];

        Assert.All(outcomes, status => Assert.Equal(HttpStatusCode.InternalServerError, status));
        var after = await owner.TaskAsync(task.Id);
        Assert.Equal(("하나", 0, todo, null, null), (after.Title, after.Version, after.Status.Id, after.CompletedAt, after.DeletedAt));
        Assert.Equal(task.UpdatedAt, after.UpdatedAt);
        Assert.Empty(after.Tags);
        Assert.NotNull((await owner.TaskAsync(trashed.Id)).DeletedAt);
    }

    [Fact]
    public async Task Purging_is_undone_when_its_record_fails()
    {
        using var factory = With(new FailAuditInterceptor(AuditEvents.TaskPurged));
        var (owner, _, projectId, _) = await factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하나");
        (await owner.DeleteAsync($"{Tasks}/{task.Id}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.DeleteAsync($"{Tasks}/{task.Id}/permanent")).StatusCode);

        Assert.Equal((1, 2), await factory.QueryDbAsync(db => (db.Tasks.Count(), db.TaskHistory.Count())));
    }

    [Theory]
    [InlineData("moveTo")]
    [InlineData("trashTasks")]
    public async Task Deleting_a_status_leaves_its_tasks_alone_when_its_record_fails(string choice)
    {
        using var factory = With(new FailAuditInterceptor(AuditEvents.StatusDeleted));
        var (owner, _, projectId, _) = await factory.ProjectWithMemberAsync();
        var (_, inProgress, done) = await owner.DefaultStatusesAsync(projectId);
        var task = await owner.CreateTaskAsync(projectId, "하나", inProgress);

        var response = await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}?{choice}={(choice == "moveTo" ? done : "true")}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var after = await owner.TaskAsync(task.Id);
        Assert.Equal((inProgress, null, null), (after.Status.Id, after.DeletedAt, after.CompletedAt));
        Assert.Single(await owner.HistoryAsync(task.Id));
    }

    [Fact]
    public async Task Removing_a_member_leaves_the_tasks_assigned_when_its_record_fails()
    {
        using var factory = With(new FailAuditInterceptor(AuditEvents.ProjectMemberRemoved));
        var (owner, _, projectId, memberId) = await factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하나", assigneeId: memberId);

        Assert.Equal(HttpStatusCode.InternalServerError, (await owner.DeleteAsync($"{Members(projectId)}/{memberId}")).StatusCode);

        var after = await owner.TaskAsync(task.Id);
        Assert.Equal((memberId, 0), (after.Assignee!.Id, after.Version));
    }

    // ── 권한을 본 뒤 잠그기 전에 바뀐 것 ──

    /// <summary>모두 프로젝트를 잠근 뒤 새로 읽은 값으로 다시 본다. 트랜잭션이 시작될 때 다른 요청이 먼저 확정한 것처럼 바꾼다.</summary>
    [Theory]
    [InlineData("UPDATE tasks SET deleted_at = @p0", HttpStatusCode.Conflict, "task_in_trash")]
    [InlineData("DELETE FROM tasks WHERE created_at < @p0", HttpStatusCode.NotFound, "task_not_found")]
    [InlineData("UPDATE projects SET deleted_at = @p0", HttpStatusCode.Conflict, "project_in_trash")]
    public async Task Changes_look_again_after_locking_the_project(string sql, HttpStatusCode status, string code)
    {
        var first = new RunOnTransactionStartInterceptor(sql, () => DateTime.UtcNow);
        using var factory = With(first);
        var (owner, _, projectId, _) = await factory.ProjectWithMemberAsync();
        var (_, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var tag = await owner.CreateTagAsync(projectId, "bug");
        var task = await owner.CreateTaskAsync(projectId, "하나");

        Func<Task<HttpResponseMessage>>[] requests =
        [
            () => owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, title = "x" }),
            () => owner.PutAsJsonAsync(Position(task.Id), new { statusId = inProgress }),
            () => owner.PostAsync($"{Tasks}/{task.Id}/tags/{tag.Id}", null),
            () => owner.DeleteAsync($"{Tasks}/{task.Id}"),
        ];
        foreach (var request in requests)
        {
            first.Armed = true;
            Assert.Equal((status, code), await request().OutcomeAsync());
            Assert.False(first.Armed);
        }

        // 거절하면 끼워 넣은 변경까지 되돌려지므로 작업은 그대로다.
        Assert.Equal("하나", (await owner.TaskAsync(task.Id)).Title);
    }

    [Fact]
    public async Task A_member_who_just_left_is_not_assigned()
    {
        var leave = new RunOnTransactionStartInterceptor("DELETE FROM project_members WHERE user_id = (SELECT id FROM users WHERE normalized_username = @p0)", () => "member");
        using var factory = With(leave);
        var (owner, _, projectId, memberId) = await factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하나");

        leave.Armed = true;
        Assert.Equal((HttpStatusCode.BadRequest, "task_assignee_not_member"), await owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, assigneeId = memberId }).OutcomeAsync());
        leave.Armed = true;
        Assert.Equal((HttpStatusCode.BadRequest, "task_assignee_not_member"), await owner.PostAsJsonAsync(ProjectTasks(projectId), new { title = "둘", assigneeId = memberId }).OutcomeAsync());
    }

    /// <summary>정리 작업이 목록을 읽은 뒤 복원했다가 다시 휴지통에 넣은 작업은 보관 기간이 새로 시작된 것이다.</summary>
    [Fact]
    public async Task The_cleanup_keeps_a_task_put_back_into_the_trash_after_it_listed_it()
    {
        var retrash = new RunOnTransactionStartInterceptor("UPDATE tasks SET deleted_at = @p0", () => DateTime.UtcNow);
        using var factory = With(retrash);
        var (owner, _, projectId, _) = await factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하나");
        (await owner.DeleteAsync($"{Tasks}/{task.Id}")).EnsureSuccessStatusCode();
        await factory.WithDbAsync(db => db.Tasks.Single().DeletedAt = DateTime.UtcNow.AddDays(-8));

        retrash.Armed = true;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<TaskTrashService>().PurgeExpiredAsync(CancellationToken.None));
        }

        Assert.False(retrash.Armed);
        Assert.Equal(1, await factory.QueryDbAsync(db => db.Tasks.Count()));
        Assert.Empty(await factory.LogsAsync(AuditEvents.TaskPurged));
    }

    // ── 잠금과 DB 제약 ──

    [Fact]
    public async Task Helpers_that_need_a_transaction_refuse_to_run_without_one()
    {
        using var factory = new RanaApiFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RanaDbContext>();
        var assignments = scope.ServiceProvider.GetRequiredService<TaskAssignments>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.LockProjectAsync(Guid.CreateVersion7(), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => assignments.UnassignAllAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), "member_removed", CancellationToken.None));
    }

    /// <summary>코드가 잘못해도 DB가 다른 프로젝트의 상태와 태그, 구성원이 아닌 담당자를 막는다.</summary>
    [Fact]
    public async Task The_database_refuses_links_across_projects()
    {
        using var factory = new RanaApiFactory();
        var (owner, _, projectId, _) = await factory.ProjectWithMemberAsync();
        var other = await owner.CreateProjectAsync("OTHER");
        var (otherStatus, _, _) = await owner.DefaultStatusesAsync(other.Id);
        var otherTag = await owner.CreateTagAsync(other.Id, "bug");
        await factory.SignedInAsync("outsider");
        var outsiderId = await factory.IdOfAsync("outsider");
        var task = await owner.CreateTaskAsync(projectId, "하나");

        Action<RanaDbContext>[] wrong =
        [
            db => db.Tasks.Single(t => t.Id == task.Id).StatusId = otherStatus,
            db => db.Tasks.Single(t => t.Id == task.Id).AssigneeId = outsiderId,
            db => db.TaskTags.Add(new TaskTag { ProjectId = projectId, TaskId = task.Id, TagId = otherTag.Id }),
            db => db.TaskTags.Add(new TaskTag { ProjectId = other.Id, TaskId = task.Id, TagId = otherTag.Id }),
        ];
        foreach (var change in wrong)
        {
            var exception = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(change));
            Assert.True(DbErrors.IsForeignKeyViolation(exception));
        }
    }
}
