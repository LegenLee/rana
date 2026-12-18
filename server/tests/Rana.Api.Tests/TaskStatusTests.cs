using System.Net;
using System.Net.Http.Json;
using Rana.Api.Features.Audit;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.ProjectTestKit;
using static Rana.Api.Tests.TaskTestKit;

namespace Rana.Api.Tests;

/// <summary>작업 상태: 이름과 분류의 규칙, 열 순서, 작업이 있는 상태 지우기.</summary>
public sealed class TaskStatusTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    // ── 만들고 고치기 ──

    [Fact]
    public async Task New_statuses_go_right_before_the_done_one()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();

        var review = await owner.CreateStatusAsync(projectId, "  검토 중 ");
        await owner.CreateStatusAsync(projectId, "배포 대기", "todo");

        var statuses = await owner.StatusesAsync(projectId);
        Assert.Equal(["시작 전", "작업 중", "검토 중", "배포 대기", "완료"], statuses.Select(s => s.Name));
        Assert.Equal((review.Id, TaskStatusCategory.InProgress), (statuses[2].Id, statuses[2].Category));
        var log = (await _factory.LogsAsync(AuditEvents.StatusCreated)).Single(l => l.TargetId == review.Id);
        Assert.Equal((AuditTargets.Status, projectId), (log.TargetType, log.ProjectId));
        Assert.Equal(("RANA", "검토 중", "in_progress"), (DetailsOf(log).GetProperty("key").GetString(), DetailsOf(log).GetProperty("name").GetString(), DetailsOf(log).GetProperty("category").GetString()));
    }

    [Fact]
    public async Task Names_are_unique_whatever_the_case_and_checked()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var review = await owner.CreateStatusAsync(projectId, "Review");
        var other = await owner.CreateStatusAsync(projectId, "Other");

        Assert.Equal((HttpStatusCode.Conflict, "status_name_taken"), await owner.PostAsJsonAsync(Statuses(projectId), new { name = " rEVIEW", category = "todo" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "status_name_taken"), await owner.PatchAsJsonAsync($"{Statuses(projectId)}/{other.Id}", new { name = "REVIEW" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "status_name_empty"), await owner.PostAsJsonAsync(Statuses(projectId), new { name = " ", category = "todo" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "status_name_too_long"), await owner.PostAsJsonAsync(Statuses(projectId), new { name = new string('가', 65), category = "todo" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "color_invalid"), await owner.PostAsJsonAsync(Statuses(projectId), new { name = "x", category = "todo", color = "red" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await owner.PostAsJsonAsync(Statuses(projectId), new { name = "x", category = 7 }).OutcomeAsync());

        // 자기 이름의 대소문자만 바꾸는 것은 된다.
        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsJsonAsync($"{Statuses(projectId)}/{review.Id}", new { name = "REVIEW" })).StatusCode);
    }

    [Fact]
    public async Task Changes_are_recorded_with_before_and_after_and_no_change_is_not()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var review = await owner.CreateStatusAsync(projectId, "검토 중");

        var updated = await owner.PatchAsJsonAsync($"{Statuses(projectId)}/{review.Id}", new { name = "리뷰", color = "#3B82F6", category = "todo" }).ReadAsync<Features.TaskStatuses.TaskStatusResponse>();
        Assert.Equal(("리뷰", "#3b82f6", TaskStatusCategory.Todo), (updated.Name, updated.Color, updated.Category));
        (await owner.PatchAsJsonAsync($"{Statuses(projectId)}/{review.Id}", new { name = "리뷰" })).EnsureSuccessStatusCode();

        var changes = DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.StatusUpdated))).GetProperty("changes");
        Assert.Equal(("검토 중", "리뷰"), (changes.GetProperty("name").GetProperty("before").GetString(), changes.GetProperty("name").GetProperty("after").GetString()));
        Assert.Equal(("in_progress", "todo"), (changes.GetProperty("category").GetProperty("before").GetString(), changes.GetProperty("category").GetProperty("after").GetString()));
        Assert.Equal("#3b82f6", changes.GetProperty("color").GetProperty("after").GetString());
    }

    [Fact]
    public async Task There_is_always_exactly_one_done_status()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, _, done) = await owner.DefaultStatusesAsync(projectId);

        Assert.Equal((HttpStatusCode.Conflict, "status_done_exists"), await owner.PostAsJsonAsync(Statuses(projectId), new { name = "배포 완료", category = "done" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "status_done_exists"), await owner.PatchAsJsonAsync($"{Statuses(projectId)}/{todo}", new { category = "done" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "status_done_fixed"), await owner.PatchAsJsonAsync($"{Statuses(projectId)}/{done}", new { category = "todo" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "status_done_fixed"), await owner.DeleteAsync($"{Statuses(projectId)}/{done}").OutcomeAsync());

        // 이름, 색, 순서는 바꿀 수 있고, 같은 분류를 보내는 것은 바꾸는 것이 아니다.
        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsJsonAsync($"{Statuses(projectId)}/{done}", new { name = "끝", color = "#00ff00", category = "done" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync($"{Statuses(projectId)}/{done}/position", new { afterStatusId = (Guid?)null })).StatusCode);
        Assert.Equal(["끝", "시작 전", "작업 중"], (await owner.StatusesAsync(projectId)).Select(s => s.Name));
    }

    // ── 순서 ──

    [Fact]
    public async Task Columns_can_be_reordered()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, done) = await owner.DefaultStatusesAsync(projectId);
        Task<(HttpStatusCode, string?)> MoveAsync(Guid statusId, Guid? after) => owner.PutAsJsonAsync($"{Statuses(projectId)}/{statusId}/position", new { afterStatusId = after }).OutcomeAsync();

        Assert.Equal((HttpStatusCode.NoContent, null), await MoveAsync(todo, inProgress));
        Assert.Equal([inProgress, todo, done], (await owner.StatusesAsync(projectId)).Select(s => s.Id));
        var log = Assert.Single(await _factory.LogsAsync(AuditEvents.StatusUpdated));
        var position = DetailsOf(log).GetProperty("changes").GetProperty("position");
        Assert.Equal((0, 1), (position.GetProperty("before").GetInt32(), position.GetProperty("after").GetInt32()));

        // 이미 그 자리면 기록하지 않는다.
        Assert.Equal((HttpStatusCode.NoContent, null), await MoveAsync(todo, inProgress));
        Assert.Single(await _factory.LogsAsync(AuditEvents.StatusUpdated));

        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await MoveAsync(todo, todo));
        Assert.Equal((HttpStatusCode.BadRequest, "status_unknown"), await MoveAsync(todo, Guid.CreateVersion7()));
        Assert.Equal((HttpStatusCode.NotFound, "status_not_found"), await MoveAsync(Guid.CreateVersion7(), null));
        // 자리를 빠뜨리면 맨 앞으로 보내지 않고 거절한다.
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await owner.PutAsJsonAsync($"{Statuses(projectId)}/{todo}/position", new { }).OutcomeAsync());
    }

    /// <summary>a0와 이 키 사이에 끼우면 65자가 되어 칼럼 길이를 넘는다.</summary>
    internal static readonly string LongSortKey = "a0" + new string('0', 61) + "1";

    [Fact]
    public async Task Sort_keys_that_grew_too_long_are_given_out_again()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, done) = await owner.DefaultStatusesAsync(projectId);
        await _factory.WithDbAsync(db => db.TaskStatuses.Single(s => s.Id == inProgress).SortKey = LongSortKey);

        (await owner.PutAsJsonAsync($"{Statuses(projectId)}/{done}/position", new { afterStatusId = todo })).EnsureSuccessStatusCode();

        Assert.Equal([todo, done, inProgress], (await owner.StatusesAsync(projectId)).Select(s => s.Id));
        Assert.All(await _factory.QueryDbAsync(db => db.TaskStatuses.Select(s => s.SortKey).ToList()), key => Assert.InRange(key.Length, 2, 3));
    }

    // ── 지우기 ──

    [Fact]
    public async Task An_empty_status_is_just_deleted()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var review = await owner.CreateStatusAsync(projectId, "검토 중");

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Statuses(projectId)}/{review.Id}")).StatusCode);

        Assert.DoesNotContain(await owner.StatusesAsync(projectId), s => s.Id == review.Id);
        var details = DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.StatusDeleted)));
        Assert.Equal(("검토 중", 0, 0), (details.GetProperty("name").GetString(), details.GetProperty("movedTasks").GetInt32(), details.GetProperty("trashedTasks").GetInt32()));
        Assert.Equal((HttpStatusCode.NotFound, "status_not_found"), await owner.DeleteAsync($"{Statuses(projectId)}/{review.Id}").OutcomeAsync());
    }

    [Fact]
    public async Task A_status_with_tasks_needs_a_choice()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        await owner.CreateTaskAsync(projectId, "하나", inProgress);
        await owner.CreateTaskAsync(projectId, "둘", inProgress);

        var refused = await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        using var problem = System.Text.Json.JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
        Assert.Equal(("status_in_use", 2), (problem.RootElement.GetProperty("code").GetString(), problem.RootElement.GetProperty("params").GetProperty("count").GetInt32()));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}?moveTo={todo}&trashTasks=true").OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}?moveTo={inProgress}").OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "status_unknown"), await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}?moveTo={Guid.CreateVersion7()}").OutcomeAsync());
        Assert.Equal(["하나", "둘"], await owner.ColumnAsync(projectId, inProgress));
    }

    [Fact]
    public async Task Tasks_move_to_the_bottom_of_the_chosen_status_in_order()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, done) = await owner.DefaultStatusesAsync(projectId);
        await owner.CreateTaskAsync(projectId, "이미 끝남", done);
        var one = await owner.CreateTaskAsync(projectId, "하나", inProgress);
        var two = await owner.CreateTaskAsync(projectId, "둘", inProgress);
        var trashed = await owner.CreateTaskAsync(projectId, "버린 것", inProgress);
        await owner.MoveAfterAsync(two.Id, inProgress, null);
        (await owner.DeleteAsync($"{Tasks}/{trashed.Id}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}?moveTo={done}")).StatusCode);

        Assert.Equal(["이미 끝남", "둘", "하나"], await owner.ColumnAsync(projectId, done));
        var moved = await owner.TaskAsync(one.Id);
        Assert.NotNull(moved.CompletedAt);
        Assert.Equal(one.Version, moved.Version);
        var entry = (await owner.HistoryAsync(one.Id))[0];
        Assert.Equal(("status", "status_deleted", "작업 중", "완료"), (entry.Field, entry.Cause, entry.Old!.Status!.Name, entry.New!.Status!.Name));

        // 휴지통에 있던 것은 완료가 아니라 기본 상태로 돌려 둔다.
        var kept = await owner.TaskAsync(trashed.Id);
        Assert.Equal((todo, null), (kept.Status.Id, kept.CompletedAt));
        Assert.NotNull(kept.DeletedAt);

        var details = DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.StatusDeleted)));
        Assert.Equal(("완료", 2, 0), (details.GetProperty("movedTo").GetString(), details.GetProperty("movedTasks").GetInt32(), details.GetProperty("trashedTasks").GetInt32()));
    }

    [Fact]
    public async Task Tasks_can_go_to_the_trash_with_their_status_and_come_back_to_the_default_one()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var task = await owner.CreateTaskAsync(projectId, "하나", inProgress);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}?trashTasks=true")).StatusCode);

        Assert.Empty((await owner.TasksAsync(projectId)).Tasks);
        Assert.Equal(["하나"], (await owner.TasksAsync(projectId, "?trashed=true")).Tasks.Select(t => t.Title));
        var entries = (await owner.HistoryAsync(task.Id)).Where(h => h.Cause == "status_deleted").ToList();
        Assert.Equal(["status", "trashed"], entries.Select(h => h.Field).Order());
        Assert.Equal(1, DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.StatusDeleted))).GetProperty("trashedTasks").GetInt32());

        (await owner.PostAsync($"{Tasks}/{task.Id}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal(todo, (await owner.TaskAsync(task.Id)).Status.Id);
    }

    [Fact]
    public async Task Tasks_in_the_trash_do_not_keep_a_status_from_being_deleted()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var task = await owner.CreateTaskAsync(projectId, "버린 것", inProgress);
        (await owner.DeleteAsync($"{Tasks}/{task.Id}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}")).StatusCode);

        Assert.Equal(todo, (await owner.TaskAsync(task.Id)).Status.Id);
        Assert.Equal("status_deleted", (await owner.HistoryAsync(task.Id))[0].Cause);
    }

    /// <summary>시작 전 분류가 없으면 완료가 아닌 첫 상태가 기본이다. 그 마지막 하나는 지울 수 없다.</summary>
    [Fact]
    public async Task The_last_status_that_is_not_done_stays()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, done) = await owner.DefaultStatusesAsync(projectId);
        (await owner.DeleteAsync($"{Statuses(projectId)}/{todo}")).EnsureSuccessStatusCode();

        Assert.Equal(inProgress, (await owner.CreateTaskAsync(projectId, "하나")).Status.Id);
        Assert.Equal((HttpStatusCode.Conflict, "status_last_open"), await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}?moveTo={done}").OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "status_last_open"), await owner.DeleteAsync($"{Statuses(projectId)}/{inProgress}?trashTasks=true").OutcomeAsync());
    }

    // ── 권한 ──

    [Fact]
    public async Task Members_read_and_only_status_manage_changes()
    {
        var (owner, member, projectId, _) = await _factory.ProjectWithMemberAsync(ProjectActions.TaskCreate);
        var (todo, _, _) = await owner.DefaultStatusesAsync(projectId);
        var denied = (HttpStatusCode.Forbidden, "permission_denied");

        Assert.Equal(3, (await member.StatusesAsync(projectId)).Length);
        Assert.Equal(denied, await member.PostAsJsonAsync(Statuses(projectId), new { name = "x", category = "todo" }).OutcomeAsync());
        Assert.Equal(denied, await member.PatchAsJsonAsync($"{Statuses(projectId)}/{todo}", new { name = "x" }).OutcomeAsync());
        Assert.Equal(denied, await member.PutAsJsonAsync($"{Statuses(projectId)}/{todo}/position", new { afterStatusId = (Guid?)null }).OutcomeAsync());
        Assert.Equal(denied, await member.DeleteAsync($"{Statuses(projectId)}/{todo}").OutcomeAsync());

        var outsider = await _factory.SignedInAsync("outsider");
        Assert.Equal((HttpStatusCode.NotFound, "project_not_found"), await outsider.GetAsync(Statuses(projectId)).OutcomeAsync());
        (await owner.DeleteAsync($"{Projects}/{projectId}")).EnsureSuccessStatusCode();
        Assert.Equal((HttpStatusCode.Conflict, "project_in_trash"), await owner.GetAsync(Statuses(projectId)).OutcomeAsync());
    }

    /// <summary>status.manage만으로 작업까지 옮기거나 치울 수는 없다.</summary>
    [Fact]
    public async Task Moving_or_trashing_the_tasks_of_a_status_needs_that_action_too()
    {
        var (owner, member, projectId, _) = await _factory.ProjectWithMemberAsync(ProjectActions.StatusManage);
        var (todo, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var task = await owner.CreateTaskAsync(projectId, "하나", inProgress);

        async Task AssertDeniedAsync(string query, ProjectAction action)
        {
            var response = await member.DeleteAsync($"{Statuses(projectId)}/{inProgress}{query}");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using var problem = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(action.Key, problem.RootElement.GetProperty("params").GetProperty("action").GetString());
        }

        await AssertDeniedAsync($"?moveTo={todo}", ProjectActions.TaskChangeStatus);
        await AssertDeniedAsync("?trashTasks=true", ProjectActions.TaskDelete);
        Assert.Equal(inProgress, (await owner.TaskAsync(task.Id)).Status.Id);
        // 빈 상태는 status.manage만으로 지운다.
        Assert.Equal(HttpStatusCode.NoContent, (await member.DeleteAsync($"{Statuses(projectId)}/{todo}")).StatusCode);
    }
}
