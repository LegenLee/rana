using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Tasks;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Core.Projects;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.ProjectTestKit;
using static Rana.Api.Tests.TaskTestKit;

namespace Rana.Api.Tests;

/// <summary>작업 만들기, 읽기, 고치기, 옮기기, 태그, 휴지통, 그리고 구성원이 빠질 때의 담당자.</summary>
public sealed class TaskApiTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    // ── 만들기 ──

    [Fact]
    public async Task A_title_is_enough_and_tasks_go_to_the_bottom_of_the_default_status()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, _, _) = await owner.DefaultStatusesAsync(projectId);

        var first = await owner.CreateTaskAsync(projectId, "  로그인 화면  ");
        await owner.CreateTaskAsync(projectId, "둘째");

        Assert.Equal(("RANA-1", "로그인 화면", todo), (first.Number, first.Title, first.Status.Id));
        Assert.Equal((null, null, null, null), (first.Content, first.Assignee, first.CompletedAt, first.DeletedAt));
        Assert.Equal((await _factory.IdOfAsync("founder"), 0), (first.Author.Id, first.Version));
        Assert.Equal(["로그인 화면", "둘째"], await owner.ColumnAsync(projectId, todo));
        Assert.Equal("created", Assert.Single(await owner.HistoryAsync(first.Id)).Field);
    }

    [Fact]
    public async Task Everything_can_be_set_at_once_with_only_task_create()
    {
        var (owner, member, projectId, memberId) = await _factory.ProjectWithMemberAsync(ProjectActions.TaskCreate);
        var (_, _, done) = await owner.DefaultStatusesAsync(projectId);
        var tag = await owner.CreateTagAsync(projectId, "bug", "#FF0000");

        var task = await member.PostAsJsonAsync(
            ProjectTasks(projectId),
            new { title = "다 채움", content = "# 제목\n\n본문 ", statusId = done, assigneeId = memberId, startDate = "2026-12-10", dueDate = "2026-12-10", tagIds = new[] { tag.Id, tag.Id } })
            .ReadAsync<TaskDetailResponse>(HttpStatusCode.Created);

        Assert.Equal(("# 제목\n\n본문 ", done, memberId), (task.Content, task.Status.Id, task.Assignee!.Id));
        Assert.Equal((new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 10)), (task.StartDate, task.DueDate));
        Assert.Equal(("bug", "#ff0000"), (Assert.Single(task.Tags).Name, task.Tags[0].Color));
        // 만들자마자 완료면 걸린 시간은 0이다 (완료 시각이 만든 시각보다 이르면 음수가 나온다).
        Assert.Equal(task.CreatedAt, task.CompletedAt);
    }

    [Fact]
    public async Task Wrong_values_are_refused_and_use_up_no_number()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        await _factory.SignedInAsync("outsider");
        var outsiderId = await _factory.IdOfAsync("outsider");
        var other = await owner.CreateProjectAsync("OTHER");
        var (otherStatus, _, _) = await owner.DefaultStatusesAsync(other.Id);
        var otherTag = await owner.CreateTagAsync(other.Id, "bug");
        Task<(HttpStatusCode, string?)> TryAsync(object body) => owner.PostAsJsonAsync(ProjectTasks(projectId), body).OutcomeAsync();

        Assert.Equal((HttpStatusCode.BadRequest, "task_title_empty"), await TryAsync(new { title = "  " }));
        Assert.Equal((HttpStatusCode.BadRequest, "task_title_too_long"), await TryAsync(new { title = new string('가', 513) }));
        Assert.Equal((HttpStatusCode.BadRequest, "task_content_too_long"), await TryAsync(new { title = "x", content = new string('가', 65537) }));
        Assert.Equal((HttpStatusCode.BadRequest, "task_dates_invalid"), await TryAsync(new { title = "x", startDate = "2026-12-11", dueDate = "2026-12-10" }));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await TryAsync(new { title = "x", dueDate = "12/10/2026" }));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await TryAsync(new { }));
        Assert.Equal((HttpStatusCode.BadRequest, "status_unknown"), await TryAsync(new { title = "x", statusId = otherStatus }));
        Assert.Equal((HttpStatusCode.BadRequest, "tag_unknown"), await TryAsync(new { title = "x", tagIds = new[] { otherTag.Id } }));
        Assert.Equal((HttpStatusCode.BadRequest, "task_assignee_not_member"), await TryAsync(new { title = "x", assigneeId = outsiderId }));

        Assert.Equal("RANA-1", (await owner.CreateTaskAsync(projectId, "첫 작업")).Number);
        Assert.Equal(65536, (await owner.CreateTaskAsync(projectId, "긴 본문", content: new string('가', 65536))).Content!.Length);
    }

    /// <summary>LLM이 여럿을 한꺼번에 만들어도 번호와 자리가 겹치지 않고, 모두 성공한다.</summary>
    [Fact]
    public async Task Tasks_created_at_once_get_their_own_numbers_and_places()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();

        await Task.WhenAll(Enumerable.Range(1, 20).Select(i => owner.CreateTaskAsync(projectId, $"작업 {i}")));

        var tasks = await _factory.QueryDbAsync(db => db.Tasks.Select(t => new { t.Number, t.SortKey }).ToList());
        Assert.Equal(Enumerable.Range(1, 20), tasks.Select(t => t.Number).Order());
        Assert.Equal(20, tasks.Select(t => t.SortKey).Distinct().Count());
    }

    // ── 읽기와 목록 ──

    [Fact]
    public async Task Tasks_are_found_by_number_whatever_the_case()
    {
        var (owner, member, projectId, _) = await _factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하나", content: "본문");

        var found = await member.GetAsync($"{Tasks}/by-number/rana-1").ReadAsync<TaskDetailResponse>();

        Assert.Equal((task.Id, "본문"), (found.Id, found.Content));
        Assert.Equal((HttpStatusCode.NotFound, "task_not_found"), await owner.GetAsync($"{Tasks}/by-number/RANA-2").OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "task_not_found"), await owner.GetAsync($"{Tasks}/by-number/nonsense").OutcomeAsync());
    }

    [Fact]
    public async Task People_outside_the_project_do_not_learn_that_a_task_exists()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "비밀");
        var outsider = await _factory.SignedInAsync("outsider");
        var (todo, _, _) = await owner.DefaultStatusesAsync(projectId);
        var hidden = (HttpStatusCode.NotFound, "task_not_found");

        Assert.Equal(hidden, await outsider.GetAsync($"{Tasks}/{task.Id}").OutcomeAsync());
        Assert.Equal(hidden, await outsider.GetAsync($"{Tasks}/by-number/RANA-1").OutcomeAsync());
        Assert.Equal(hidden, await outsider.GetAsync(History(task.Id)).OutcomeAsync());
        Assert.Equal(hidden, await outsider.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, title = "x" }).OutcomeAsync());
        Assert.Equal(hidden, await outsider.PutAsJsonAsync(Position(task.Id), new { statusId = todo }).OutcomeAsync());
        Assert.Equal(hidden, await outsider.DeleteAsync($"{Tasks}/{task.Id}").OutcomeAsync());
        Assert.Equal(hidden, await outsider.PostAsync($"{Tasks}/{task.Id}/restore", null).OutcomeAsync());
        Assert.Equal(hidden, await outsider.DeleteAsync($"{Tasks}/{task.Id}/permanent").OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "project_not_found"), await outsider.GetAsync(ProjectTasks(projectId)).OutcomeAsync());

        // 시스템 관리자는 구성원이 아니어도 본다.
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);
        Assert.Equal(task.Id, (await admin.TaskAsync(task.Id)).Id);
    }

    [Fact]
    public async Task The_list_follows_the_board_and_can_be_filtered()
    {
        var (owner, _, projectId, memberId) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, done) = await owner.DefaultStatusesAsync(projectId);
        var tag = await owner.CreateTagAsync(projectId, "bug");
        await owner.CreateTaskAsync(projectId, "끝난 것", done);
        await owner.CreateTaskAsync(projectId, "Login 화면", inProgress, memberId, tagIds: [tag.Id]);
        await owner.CreateTaskAsync(projectId, "나중에", todo, content: "본문");
        async Task<string[]> TitlesAsync(string query) => [.. (await owner.TasksAsync(projectId, query)).Tasks.Select(t => t.Title)];

        Assert.Equal(["나중에", "Login 화면", "끝난 것"], await TitlesAsync(""));
        Assert.Equal(["Login 화면"], await TitlesAsync($"?statusId={inProgress}"));
        Assert.Equal(["Login 화면"], await TitlesAsync("?category=in_progress"));
        Assert.Equal(["Login 화면"], await TitlesAsync($"?assigneeId={memberId}"));
        Assert.Equal(["나중에", "끝난 것"], await TitlesAsync("?unassigned=true"));
        Assert.Equal(["Login 화면"], await TitlesAsync($"?tagId={tag.Id}"));
        Assert.Equal(["Login 화면"], await TitlesAsync("?search=LOGIN"));

        var page = await owner.TasksAsync(projectId, "?limit=1&offset=1");
        Assert.Equal((3, "Login 화면"), (page.Total, Assert.Single(page.Tasks).Title));
        Assert.Equal("bug", Assert.Single(page.Tasks[0].Tags).Name);

        Assert.All(
            new[] { "?limit=0", "?limit=201", "?offset=-1", "?category=later", "?category=InProgress", $"?assigneeId={memberId}&unassigned=true" },
            query => Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), owner.GetAsync($"{ProjectTasks(projectId)}{query}").OutcomeAsync().Result));
    }

    // ── 고치기 ──

    [Fact]
    public async Task Only_sent_fields_change_and_each_leaves_one_history_entry()
    {
        var (owner, member, projectId, memberId) = await _factory.ProjectWithMemberAsync(ProjectActions.TaskUpdate);
        var task = await owner.CreateTaskAsync(projectId, "옛 제목", content: "옛 본문");

        var updated = await member.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, title = "새 제목", assigneeId = memberId, dueDate = "2026-12-24" }).ReadAsync<TaskDetailResponse>();

        Assert.Equal(("새 제목", "옛 본문", memberId, 1), (updated.Title, updated.Content, updated.Assignee!.Id, updated.Version));
        var history = (await owner.HistoryAsync(task.Id)).Where(h => h.Field != "created").ToDictionary(h => h.Field);
        Assert.Equal(["assignee", "due_date", "title"], history.Keys.Order());
        Assert.Equal(("옛 제목", "새 제목"), (history["title"].Old!.Text, history["title"].New!.Text));
        Assert.Equal((null, memberId), (history["assignee"].Old, history["assignee"].New!.User!.Id));
        Assert.Equal((null, "2026-12-24"), (history["due_date"].Old, history["due_date"].New!.Text));
        Assert.All(history.Values, h => Assert.Equal((memberId, ChangeVia.Web, null), (h.Actor.Id, h.Via, h.Cause)));

        // null은 지우기다. 바뀐 것이 없으면 버전도 이력도 그대로다.
        var cleared = await member.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 1, assigneeId = (Guid?)null, dueDate = (string?)null, content = "" }).ReadAsync<TaskDetailResponse>();
        Assert.Equal((null, null, null, 2), (cleared.Assignee, cleared.DueDate, cleared.Content, cleared.Version));
        var count = (await owner.HistoryAsync(task.Id)).Length;
        var same = await member.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 2, title = " 새 제목 ", content = (string?)null }).ReadAsync<TaskDetailResponse>();
        Assert.Equal((2, count), (same.Version, (await owner.HistoryAsync(task.Id)).Length));
    }

    [Fact]
    public async Task A_stale_version_is_refused_but_moving_and_tagging_do_not_make_it_stale()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (_, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var tag = await owner.CreateTagAsync(projectId, "bug");
        var task = await owner.CreateTaskAsync(projectId, "하나");

        // 본문을 고치는 사이 누가 카드를 옮기고 태그를 붙였다.
        await owner.MoveToAsync(task.Id, inProgress);
        (await owner.PostAsync($"{Tasks}/{task.Id}/tags/{tag.Id}", null)).EnsureSuccessStatusCode();
        Assert.Equal(1, (await owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, content = "긴 본문" }).ReadAsync<TaskDetailResponse>()).Version);

        Assert.Equal((HttpStatusCode.Conflict, "task_changed"), await owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, content = "덮어쓰기" }).OutcomeAsync());
        Assert.Equal("긴 본문", (await owner.TaskAsync(task.Id)).Content);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { title = "버전 없음" }).OutcomeAsync());
    }

    [Fact]
    public async Task Wrong_edits_are_refused()
    {
        var (owner, _, projectId, memberId) = await _factory.ProjectWithMemberAsync();
        await _factory.SignedInAsync("outsider");
        var outsiderId = await _factory.IdOfAsync("outsider");
        var task = await owner.PostAsJsonAsync(ProjectTasks(projectId), new { title = "하나", startDate = "2026-12-10" }).ReadAsync<TaskDetailResponse>(HttpStatusCode.Created);
        Task<(HttpStatusCode, string?)> TryAsync(object body) => owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", body).OutcomeAsync();

        Assert.Equal((HttpStatusCode.BadRequest, "task_title_empty"), await TryAsync(new { version = 0, title = (string?)null }));
        // 보내지 않은 시작일과도 견준다.
        Assert.Equal((HttpStatusCode.BadRequest, "task_dates_invalid"), await TryAsync(new { version = 0, dueDate = "2026-12-09" }));
        Assert.Equal((HttpStatusCode.BadRequest, "task_assignee_not_member"), await TryAsync(new { version = 0, assigneeId = outsiderId }));
        Assert.Equal((HttpStatusCode.BadRequest, "task_field_not_editable"), await TryAsync(new { version = 0, statusId = Guid.CreateVersion7() }));
        Assert.Equal((HttpStatusCode.BadRequest, "task_field_not_editable"), await TryAsync(new { version = 0, tagIds = Array.Empty<Guid>() }));

        // 삭제된 계정은 구성원으로 남아 있어도 새로 맡길 수 없다.
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);
        (await admin.DeleteAsync($"/api/v1/admin/users/{memberId}")).EnsureSuccessStatusCode();
        Assert.Equal((HttpStatusCode.BadRequest, "task_assignee_not_member"), await TryAsync(new { version = 0, assigneeId = memberId }));
    }

    // ── 옮기기 ──

    [Fact]
    public async Task Cards_move_between_and_within_columns()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var a = await owner.CreateTaskAsync(projectId, "A");
        var b = await owner.CreateTaskAsync(projectId, "B");
        var c = await owner.CreateTaskAsync(projectId, "C");

        await owner.MoveAfterAsync(c.Id, todo, null);
        Assert.Equal(["C", "A", "B"], await owner.ColumnAsync(projectId, todo));
        await owner.MoveAfterAsync(c.Id, todo, a.Id);
        Assert.Equal(["A", "C", "B"], await owner.ColumnAsync(projectId, todo));
        await owner.MoveAfterAsync(a.Id, todo, b.Id);
        Assert.Equal(["C", "B", "A"], await owner.ColumnAsync(projectId, todo));
        Assert.All(new[] { a, b, c }, t => Assert.Single(owner.HistoryAsync(t.Id).Result));

        await owner.MoveToAsync(a.Id, inProgress);
        await owner.MoveToAsync(b.Id, inProgress);
        await owner.MoveAfterAsync(c.Id, inProgress, a.Id);
        Assert.Equal(["A", "C", "B"], await owner.ColumnAsync(projectId, inProgress));
        var entry = (await owner.HistoryAsync(c.Id))[0];
        Assert.Equal(("status", "시작 전", "작업 중", TaskStatusCategory.InProgress), (entry.Field, entry.Old!.Status!.Name, entry.New!.Status!.Name, entry.New.Status.Category));
    }

    /// <summary>순서를 모르는 LLM이 이미 그 상태인 작업을 다시 옮겨도 순서가 흐트러지지 않는다.</summary>
    [Fact]
    public async Task Moving_to_the_same_status_or_place_changes_nothing()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, _, _) = await owner.DefaultStatusesAsync(projectId);
        var a = await owner.CreateTaskAsync(projectId, "A");
        var b = await owner.CreateTaskAsync(projectId, "B");
        await owner.CreateTaskAsync(projectId, "C");
        var keys = await _factory.QueryDbAsync(db => db.Tasks.OrderBy(t => t.Number).Select(t => t.SortKey).ToList());

        await owner.MoveToAsync(a.Id, todo);
        await owner.MoveAfterAsync(a.Id, todo, null);
        await owner.MoveAfterAsync(b.Id, todo, a.Id);

        Assert.Equal(keys, await _factory.QueryDbAsync(db => db.Tasks.OrderBy(t => t.Number).Select(t => t.SortKey).ToList()));
    }

    [Fact]
    public async Task Completion_time_comes_and_goes_with_the_done_status()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, _, done) = await owner.DefaultStatusesAsync(projectId);
        var task = await owner.CreateTaskAsync(projectId, "하나");
        await owner.CreateTaskAsync(projectId, "둘", done);

        var completed = await owner.MoveToAsync(task.Id, done);
        Assert.NotNull(completed.CompletedAt);
        // 완료 열 안에서 순서만 바꾸면 완료 시각은 그대로다.
        Assert.Equal(completed.CompletedAt, (await owner.MoveAfterAsync(task.Id, done, null)).CompletedAt);
        Assert.Null((await owner.MoveToAsync(task.Id, todo)).CompletedAt);
    }

    [Fact]
    public async Task A_place_that_is_gone_is_refused()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var a = await owner.CreateTaskAsync(projectId, "A");
        var moved = await owner.CreateTaskAsync(projectId, "B", inProgress);
        var trashed = await owner.CreateTaskAsync(projectId, "C");
        (await owner.DeleteAsync($"{Tasks}/{trashed.Id}")).EnsureSuccessStatusCode();
        Task<(HttpStatusCode, string?)> TryAsync(object body) => owner.PutAsJsonAsync(Position(a.Id), body).OutcomeAsync();

        Assert.Equal((HttpStatusCode.Conflict, "task_position_stale"), await TryAsync(new { statusId = todo, afterTaskId = moved.Id }));
        Assert.Equal((HttpStatusCode.Conflict, "task_position_stale"), await TryAsync(new { statusId = todo, afterTaskId = trashed.Id }));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await TryAsync(new { statusId = todo, afterTaskId = a.Id }));
        Assert.Equal((HttpStatusCode.BadRequest, "status_unknown"), await TryAsync(new { statusId = Guid.CreateVersion7() }));
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await TryAsync(new { afterTaskId = (Guid?)null }));
    }

    [Fact]
    public async Task A_column_whose_keys_grew_too_long_is_numbered_again_in_the_same_order()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var a = await owner.CreateTaskAsync(projectId, "A");
        var b = await owner.CreateTaskAsync(projectId, "B");
        await owner.CreateTaskAsync(projectId, "C");
        var moving = await owner.CreateTaskAsync(projectId, "옮김", inProgress);
        await _factory.WithDbAsync(db => db.Tasks.Single(t => t.Id == b.Id).SortKey = TaskStatusTests.LongSortKey);
        Assert.Equal(["A", "B", "C"], await owner.ColumnAsync(projectId, todo));
        var version = (await owner.TaskAsync(b.Id)).Version;

        await owner.MoveAfterAsync(moving.Id, todo, a.Id);

        Assert.Equal(["A", "옮김", "B", "C"], await owner.ColumnAsync(projectId, todo));
        Assert.All(await _factory.QueryDbAsync(db => db.Tasks.Select(t => t.SortKey).ToList()), key => Assert.InRange(key.Length, 2, 3));
        Assert.Equal(version, (await owner.TaskAsync(b.Id)).Version);
    }

    // ── 태그 ──

    [Fact]
    public async Task Tags_go_on_and_off_one_at_a_time()
    {
        var (owner, member, projectId, _) = await _factory.ProjectWithMemberAsync(ProjectActions.TaskUpdate, ProjectActions.TagCreate);
        var tag = await member.CreateTagAsync(projectId, " Bug ");
        var task = await owner.CreateTaskAsync(projectId, "하나");
        var url = $"{Tasks}/{task.Id}/tags/{tag.Id}";

        Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsync(url, null)).StatusCode);
        Assert.Equal("Bug", Assert.Single((await owner.TaskAsync(task.Id)).Tags).Name);
        Assert.Equal(HttpStatusCode.NoContent, (await member.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.DeleteAsync(url)).StatusCode);
        Assert.Empty((await owner.TaskAsync(task.Id)).Tags);

        var history = (await owner.HistoryAsync(task.Id)).Where(h => h.Field.StartsWith("tag_", StringComparison.Ordinal)).ToList();
        Assert.Equal(["tag_removed", "tag_added"], history.Select(h => h.Field));
        Assert.Equal((tag.Id, "Bug"), (history[0].Old!.Tag!.Id, history[1].New!.Tag!.Name));

        var other = await owner.CreateProjectAsync("OTHER");
        var otherTag = await owner.CreateTagAsync(other.Id, "bug");
        Assert.Equal((HttpStatusCode.NotFound, "tag_not_found"), await owner.PostAsync($"{Tasks}/{task.Id}/tags/{otherTag.Id}", null).OutcomeAsync());
    }

    [Fact]
    public async Task The_tag_list_is_a_project_setting()
    {
        var (owner, member, projectId, _) = await _factory.ProjectWithMemberAsync(ProjectActions.TagCreate);
        var tag = await member.CreateTagAsync(projectId, "bug");
        var task = await owner.CreateTaskAsync(projectId, "하나", tagIds: [tag.Id]);

        Assert.Equal((HttpStatusCode.Conflict, "tag_name_taken"), await member.PostAsJsonAsync(Tags(projectId), new { name = "BUG" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "tag_name_empty"), await member.PostAsJsonAsync(Tags(projectId), new { name = "" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "tag_name_too_long"), await member.PostAsJsonAsync(Tags(projectId), new { name = new string('가', 65) }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "color_invalid"), await member.PostAsJsonAsync(Tags(projectId), new { name = "x", color = "#12345" }).OutcomeAsync());
        // 이름 바꾸기와 지우기는 만들기 동작이 있어도 프로젝트 관리자만 한다.
        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.PatchAsJsonAsync($"{Tags(projectId)}/{tag.Id}", new { name = "x" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.DeleteAsync($"{Tags(projectId)}/{tag.Id}").OutcomeAsync());

        (await owner.PatchAsJsonAsync($"{Tags(projectId)}/{tag.Id}", new { name = "결함", color = "#FF0000" })).EnsureSuccessStatusCode();
        Assert.Equal("결함", Assert.Single((await member.GetAsync(Tags(projectId)).ReadAsync<Features.Tags.TagListResponse>()).Tags).Name);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Tags(projectId)}/{tag.Id}")).StatusCode);

        Assert.Empty((await owner.TaskAsync(task.Id)).Tags);
        Assert.Single(await owner.HistoryAsync(task.Id));
        Assert.Single(await _factory.LogsAsync(AuditEvents.TagCreated));
        Assert.Equal("bug", DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.TagUpdated))).GetProperty("changes").GetProperty("name").GetProperty("before").GetString());
        var deleted = Assert.Single(await _factory.LogsAsync(AuditEvents.TagDeleted));
        Assert.Equal((AuditTargets.Tag, projectId, 1), (deleted.TargetType, deleted.ProjectId, DetailsOf(deleted).GetProperty("removedFrom").GetInt32()));
    }

    // ── 권한 ──

    [Fact]
    public async Task Each_change_needs_its_own_action()
    {
        var (owner, member, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var tag = await owner.CreateTagAsync(projectId, "bug");
        var task = await owner.CreateTaskAsync(projectId, "하나");

        async Task AssertNeedsAsync(ProjectAction action, Task<HttpResponseMessage> request)
        {
            var response = await request;
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using var problem = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(("permission_denied", action.Key), (problem.RootElement.GetProperty("code").GetString(), problem.RootElement.GetProperty("params").GetProperty("action").GetString()));
        }

        Assert.Equal("하나", (await member.TaskAsync(task.Id)).Title);
        await AssertNeedsAsync(ProjectActions.TaskCreate, member.PostAsJsonAsync(ProjectTasks(projectId), new { title = "x" }));
        await AssertNeedsAsync(ProjectActions.TaskUpdate, member.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, title = "x" }));
        await AssertNeedsAsync(ProjectActions.TaskUpdate, member.PostAsync($"{Tasks}/{task.Id}/tags/{tag.Id}", null));
        await AssertNeedsAsync(ProjectActions.TaskUpdate, member.DeleteAsync($"{Tasks}/{task.Id}/tags/{tag.Id}"));
        await AssertNeedsAsync(ProjectActions.TaskChangeStatus, member.PutAsJsonAsync(Position(task.Id), new { statusId = inProgress }));
        await AssertNeedsAsync(ProjectActions.TaskDelete, member.DeleteAsync($"{Tasks}/{task.Id}"));
        await AssertNeedsAsync(ProjectActions.TagCreate, member.PostAsJsonAsync(Tags(projectId), new { name = "x" }));
        Assert.Equal((todo, 0), ((await owner.TaskAsync(task.Id)).Status.Id, task.Version));
    }

    // ── 휴지통 ──

    [Fact]
    public async Task The_trash_is_for_people_who_manage_the_project()
    {
        var (owner, member, projectId, _) = await _factory.ProjectWithMemberAsync(ProjectActions.TaskDelete, ProjectActions.TaskUpdate);
        var (todo, _, _) = await owner.DefaultStatusesAsync(projectId);
        await owner.CreateTaskAsync(projectId, "A");
        var task = await owner.CreateTaskAsync(projectId, "B");
        await owner.CreateTaskAsync(projectId, "C");
        var inTrash = (HttpStatusCode.Conflict, "task_in_trash");

        Assert.Equal(HttpStatusCode.NoContent, (await member.DeleteAsync($"{Tasks}/{task.Id}")).StatusCode);

        // 버린 사람이라도 프로젝트를 관리하지 않으면 더는 보이지 않는다.
        Assert.Equal((HttpStatusCode.NotFound, "task_not_found"), await member.GetAsync($"{Tasks}/{task.Id}").OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "task_not_found"), await member.PostAsync($"{Tasks}/{task.Id}/restore", null).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.GetAsync($"{ProjectTasks(projectId)}?trashed=true").OutcomeAsync());
        Assert.Equal(["A", "C"], await member.ColumnAsync(projectId, todo));

        Assert.NotNull((await owner.TaskAsync(task.Id)).DeletedAt);
        Assert.Equal(inTrash, await owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, title = "x" }).OutcomeAsync());
        Assert.Equal(inTrash, await owner.PutAsJsonAsync(Position(task.Id), new { statusId = todo }).OutcomeAsync());
        Assert.Equal(inTrash, await owner.DeleteAsync($"{Tasks}/{task.Id}").OutcomeAsync());

        // 복원하면 있던 자리로 돌아온다.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"{Tasks}/{task.Id}/restore", null)).StatusCode);
        Assert.Equal(["A", "B", "C"], await owner.ColumnAsync(projectId, todo));
        Assert.Equal(["restored", "trashed", "created"], (await owner.HistoryAsync(task.Id)).Select(h => h.Field));
        Assert.Equal((HttpStatusCode.Conflict, "task_not_in_trash"), await owner.PostAsync($"{Tasks}/{task.Id}/restore", null).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "task_not_in_trash"), await owner.DeleteAsync($"{Tasks}/{task.Id}/permanent").OutcomeAsync());
        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.DeleteAsync($"{Tasks}/{task.Id}/permanent").OutcomeAsync());
    }

    /// <summary>휴지통의 작업도 자리를 지키므로, 그 앞뒤로 끼워 넣어도 키가 겹치지 않는다.</summary>
    [Fact]
    public async Task Tasks_placed_around_a_trashed_one_do_not_take_its_place()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, _, _) = await owner.DefaultStatusesAsync(projectId);
        var a = await owner.CreateTaskAsync(projectId, "A");
        var trashed = await owner.CreateTaskAsync(projectId, "버린 것");
        var c = await owner.CreateTaskAsync(projectId, "C");
        var d = await owner.CreateTaskAsync(projectId, "D");
        (await owner.DeleteAsync($"{Tasks}/{trashed.Id}")).EnsureSuccessStatusCode();

        await owner.MoveAfterAsync(d.Id, todo, a.Id);
        (await owner.PostAsync($"{Tasks}/{trashed.Id}/restore", null)).EnsureSuccessStatusCode();

        Assert.Equal(["A", "D", "버린 것", "C"], await owner.ColumnAsync(projectId, todo));
        Assert.Equal(4, (await _factory.QueryDbAsync(db => db.Tasks.Select(t => t.SortKey).ToList())).Distinct().Count());
        Assert.Equal("C", (await owner.TaskAsync(c.Id)).Title);
    }

    [Fact]
    public async Task Purging_leaves_only_an_audit_record_and_never_reuses_the_number()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var tag = await owner.CreateTagAsync(projectId, "bug");
        var task = await owner.CreateTaskAsync(projectId, "하나", tagIds: [tag.Id]);
        (await owner.DeleteAsync($"{Tasks}/{task.Id}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Tasks}/{task.Id}/permanent")).StatusCode);

        Assert.Equal((0, 0, 0, 1), await _factory.QueryDbAsync(db => (db.Tasks.Count(), db.TaskTags.Count(), db.TaskHistory.Count(), db.Tags.Count())));
        var purged = Assert.Single(await _factory.LogsAsync(AuditEvents.TaskPurged));
        Assert.Equal((AuditTargets.Task, task.Id, projectId), (purged.TargetType, purged.TargetId, purged.ProjectId));
        Assert.Equal(("RANA-1", "하나", "purged"), (DetailsOf(purged).GetProperty("number").GetString(), DetailsOf(purged).GetProperty("title").GetString(), DetailsOf(purged).GetProperty("cause").GetString()));
        Assert.Equal("RANA-2", (await owner.CreateTaskAsync(projectId, "둘")).Number);
    }

    [Fact]
    public async Task The_cleanup_purges_tasks_whose_retention_ended()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var old = await owner.CreateTaskAsync(projectId, "오래된 것");
        var recent = await owner.CreateTaskAsync(projectId, "최근 것");
        await owner.CreateTaskAsync(projectId, "산 것");
        (await owner.DeleteAsync($"{Tasks}/{old.Id}")).EnsureSuccessStatusCode();
        (await owner.DeleteAsync($"{Tasks}/{recent.Id}")).EnsureSuccessStatusCode();
        // 휴지통에 있는 프로젝트의 작업은 프로젝트를 따른다.
        var shelved = await owner.CreateProjectAsync("SHELVED");
        var shelvedTask = await owner.CreateTaskAsync(shelved.Id, "프로젝트째 버린 것");
        (await owner.DeleteAsync($"{Tasks}/{shelvedTask.Id}")).EnsureSuccessStatusCode();
        (await owner.DeleteAsync($"{Projects}/{shelved.Id}")).EnsureSuccessStatusCode();
        await _factory.WithDbAsync(db =>
        {
            db.Tasks.Single(t => t.Id == old.Id).DeletedAt = DateTime.UtcNow.AddDays(-8);
            db.Tasks.Single(t => t.Id == shelvedTask.Id).DeletedAt = DateTime.UtcNow.AddDays(-8);
        });

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<TaskTrashService>().PurgeExpiredAsync(CancellationToken.None));
        }

        Assert.Equal(["산 것", "최근 것", "프로젝트째 버린 것"], (await _factory.QueryDbAsync(db => db.Tasks.Select(t => t.Title).ToList())).Order(StringComparer.Ordinal));
        var purged = Assert.Single(await _factory.LogsAsync(AuditEvents.TaskPurged));
        Assert.Equal((old.Id, AuditActorKind.System, AuditVia.Server, "retention"), (purged.TargetId, purged.ActorKind, purged.Via, DetailsOf(purged).GetProperty("cause").GetString()));
    }

    // ── 구성원이 빠질 때 ──

    [Theory]
    [InlineData(false, "member_removed")]
    [InlineData(true, "member_left")]
    public async Task Every_task_of_a_member_who_goes_becomes_unassigned(bool leaves, string cause)
    {
        var (owner, member, projectId, memberId) = await _factory.ProjectWithMemberAsync();
        var ownerId = await _factory.IdOfAsync("founder");
        var (_, _, done) = await owner.DefaultStatusesAsync(projectId);
        var open = await owner.CreateTaskAsync(projectId, "하던 것", assigneeId: memberId);
        var completed = await owner.CreateTaskAsync(projectId, "끝낸 것", done, memberId);
        var trashed = await owner.CreateTaskAsync(projectId, "버린 것", assigneeId: memberId);
        var others = await owner.CreateTaskAsync(projectId, "남의 것", assigneeId: ownerId);
        (await owner.DeleteAsync($"{Tasks}/{trashed.Id}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NoContent, (await (leaves ? member : owner).DeleteAsync($"{Members(projectId)}/{memberId}")).StatusCode);

        foreach (var task in new[] { open, completed, trashed })
        {
            var after = await owner.TaskAsync(task.Id);
            Assert.Equal((null, task.Version + 1), (after.Assignee, after.Version));
            var entry = Assert.Single(await owner.HistoryAsync(task.Id), h => h.Field == "assignee");
            Assert.Equal((cause, memberId, null, leaves ? memberId : ownerId), (entry.Cause, entry.Old!.User!.Id, entry.New, entry.Actor.Id));
        }

        Assert.NotNull((await owner.TaskAsync(completed.Id)).CompletedAt);
        Assert.Equal(ownerId, (await owner.TaskAsync(others.Id)).Assignee!.Id);

        // 다시 들어와도 예전 담당은 돌아오지 않는다.
        await owner.AddMemberAsync(projectId, memberId);
        Assert.Null((await owner.TaskAsync(open.Id)).Assignee);
    }

    [Fact]
    public async Task Deleting_an_account_keeps_its_tasks_assigned()
    {
        var (owner, _, projectId, memberId) = await _factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하던 것", assigneeId: memberId);
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);

        (await admin.DeleteAsync($"/api/v1/admin/users/{memberId}")).EnsureSuccessStatusCode();

        var assignee = (await owner.TaskAsync(task.Id)).Assignee!;
        Assert.Equal((memberId, true), (assignee.Id, assignee.IsDeleted));
        // 담당자를 건드리지 않으면 다른 것은 고칠 수 있다.
        Assert.Equal(memberId, (await owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, title = "새 제목" }).ReadAsync<TaskDetailResponse>()).Assignee!.Id);
    }
}
