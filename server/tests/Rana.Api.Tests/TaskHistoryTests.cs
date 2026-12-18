using System.Net;
using System.Net.Http.Json;
using Rana.Api.Features.Tasks;
using Rana.Core.Entities;
using Rana.Core.Projects;
using static Rana.Api.Tests.ProjectTestKit;
using static Rana.Api.Tests.TaskTestKit;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>작업 이력: 본문의 전과 후, 커서, 경로, 그때의 이름.</summary>
public sealed class TaskHistoryTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static Task<TaskHistoryResponse> EntryAsync(HttpClient client, Guid taskId, Guid historyId) =>
        client.GetAsync($"{History(taskId)}/{historyId}").ReadAsync<TaskHistoryResponse>();

    private static async Task EditAsync(HttpClient client, Guid taskId, int version, string? content) =>
        (await client.PatchAsJsonAsync($"{Tasks}/{taskId}", new { version, content })).EnsureSuccessStatusCode();

    [Fact]
    public async Task Each_content_entry_gives_back_the_whole_text_before_and_after()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하나", content: "첫 본문");
        await EditAsync(owner, task.Id, 0, "둘째 본문");
        await EditAsync(owner, task.Id, 1, null);
        await EditAsync(owner, task.Id, 2, "넷째 본문");

        // 목록에는 본문을 싣지 않는다.
        var entries = (await owner.HistoryAsync(task.Id)).Where(h => h.Field == "content").ToList();
        Assert.Equal(3, entries.Count);
        Assert.All(entries, h => Assert.Equal((null, null), (h.Old, h.New)));

        var read = new List<(string?, string?)>();
        foreach (var entry in entries)
        {
            var full = await EntryAsync(owner, task.Id, entry.Id);
            read.Add((full.Old?.Text, full.New?.Text));
        }

        Assert.Equal([(null, "넷째 본문"), ("둘째 본문", null), ("첫 본문", "둘째 본문")], read);
    }

    /// <summary>이력 하나를 읽는 동안 누가 본문을 고쳐도, 그 이력의 후는 바로 다음에 고치기 전의 본문이다. 본문과 다음 이력 가운데 어느 것을 읽기 직전이든 같다.</summary>
    [Theory]
    [InlineData("SELECT t.content")]
    [InlineData("changed_at >")]
    public async Task An_edit_while_reading_an_entry_does_not_change_what_it_says(string query)
    {
        var edit = new RunBeforeQueryInterceptor(AuditTestKit.Sql(query));
        using var factory = new RanaApiFactory(services: AuditTestKit.With(edit));
        var (owner, _, projectId, _) = await factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하나", content: "첫 본문");
        await EditAsync(owner, task.Id, 0, "둘째 본문");
        var entry = Assert.Single(await owner.HistoryAsync(task.Id), h => h.Field == "content");

        edit.Work = () => EditAsync(owner, task.Id, 1, "셋째 본문");
        var full = await EntryAsync(owner, task.Id, entry.Id);

        Assert.Null(edit.Work);
        Assert.Equal(("첫 본문", "둘째 본문"), (full.Old!.Text, full.New!.Text));
        Assert.Equal("셋째 본문", (await owner.TaskAsync(task.Id)).Content);
    }

    /// <summary>서버 시계가 뒤로 갔어도 고친 순서가 지켜져야 고친 뒤의 본문을 바르게 찾는다.</summary>
    [Fact]
    public async Task Content_entries_stay_in_order_when_the_clock_goes_back()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하나", content: "첫 본문");
        await EditAsync(owner, task.Id, 0, "둘째 본문");
        await _factory.WithDbAsync(db => db.TaskHistory.Single(h => h.TaskId == task.Id && h.Field == TaskHistoryFields.Content).ChangedAt = DateTime.UtcNow.AddHours(1));
        await EditAsync(owner, task.Id, 1, "셋째 본문");

        var entries = (await owner.HistoryAsync(task.Id)).Where(h => h.Field == "content").ToList();

        Assert.Equal(("둘째 본문", "셋째 본문"), ((await EntryAsync(owner, task.Id, entries[0].Id)).Old!.Text, (await EntryAsync(owner, task.Id, entries[0].Id)).New!.Text));
        Assert.Equal(("첫 본문", "둘째 본문"), ((await EntryAsync(owner, task.Id, entries[1].Id)).Old!.Text, (await EntryAsync(owner, task.Id, entries[1].Id)).New!.Text));
    }

    [Fact]
    public async Task Pages_continue_from_the_cursor()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "0");
        // 한 요청에서 바뀐 여러 항목은 시각이 같다. 커서가 그 사이에 걸려도 빠지거나 겹치지 않아야 한다.
        for (var i = 1; i <= 3; i++)
        {
            (await owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = i - 1, title = $"{i}", dueDate = $"2026-12-0{i}", startDate = $"2026-11-0{i}" })).EnsureSuccessStatusCode();
        }

        var all = (await owner.HistoryAsync(task.Id)).Select(h => h.Id).ToList();
        Assert.Equal(10, all.Count);

        var paged = new List<Guid>();
        Guid? before = null;
        while (true)
        {
            var page = (await owner.GetAsync($"{History(task.Id)}?limit=4{(before is null ? "" : $"&before={before}")}").ReadAsync<TaskHistoryListResponse>()).History;
            if (page.Count == 0)
            {
                break;
            }

            paged.AddRange(page.Select(h => h.Id));
            before = page[^1].Id;
        }

        Assert.Equal(all, paged);
        var other = await owner.CreateTaskAsync(projectId, "다른 작업");
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await owner.GetAsync($"{History(other.Id)}?before={all[0]}").OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await owner.GetAsync($"{History(task.Id)}?limit=201").OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "task_history_not_found"), await owner.GetAsync($"{History(other.Id)}/{all[0]}").OutcomeAsync());
    }

    [Fact]
    public async Task Entries_keep_the_names_of_their_time()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (_, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        var tag = await owner.CreateTagAsync(projectId, "bug");
        var task = await owner.CreateTaskAsync(projectId, "하나");
        await owner.MoveToAsync(task.Id, inProgress);
        (await owner.PostAsync($"{Tasks}/{task.Id}/tags/{tag.Id}", null)).EnsureSuccessStatusCode();

        (await owner.PatchAsJsonAsync($"{Statuses(projectId)}/{inProgress}", new { name = "진행" })).EnsureSuccessStatusCode();
        (await owner.DeleteAsync($"{Tags(projectId)}/{tag.Id}")).EnsureSuccessStatusCode();

        var history = await owner.HistoryAsync(task.Id);
        Assert.Equal("작업 중", Assert.Single(history, h => h.Field == "status").New!.Status!.Name);
        Assert.Equal("bug", Assert.Single(history, h => h.Field == "tag_added").New!.Tag!.Name);
    }

    [Fact]
    public async Task The_client_that_made_the_change_is_recorded()
    {
        var (_, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var tokens = await LoginTokensAsync(_factory.CreateClient(), "founder", PermissionTestKit.Password);

        var created = await _factory.CreateClient().SendAsync(Bearer(HttpMethod.Post, ProjectTasks(projectId), tokens.AccessToken, new { title = "데스크톱에서" }));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(ChangeVia.Desktop, await _factory.QueryDbAsync(db => db.TaskHistory.Single().Via));
    }
}
