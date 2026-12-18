using System.Net;
using System.Net.Http.Json;
using Rana.Api.Features.Tags;
using Rana.Api.Features.Tasks;
using Rana.Api.Features.TaskStatuses;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using static Rana.Api.Tests.ProjectTestKit;

namespace Rana.Api.Tests;

/// <summary>작업 API 테스트가 함께 쓰는 도우미.</summary>
internal static class TaskTestKit
{
    public const string Tasks = "/api/v1/tasks";

    public static string ProjectTasks(Guid projectId) => $"{Projects}/{projectId}/tasks";

    public static string Statuses(Guid projectId) => $"{Projects}/{projectId}/statuses";

    public static string Tags(Guid projectId) => $"{Projects}/{projectId}/tags";

    public static string Position(Guid taskId) => $"{Tasks}/{taskId}/position";

    public static string History(Guid taskId) => $"{Tasks}/{taskId}/history";

    public static async Task<T> ReadAsync<T>(this Task<HttpResponseMessage> request, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await request;
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(TestHttp.Json))!;
    }

    /// <summary>founder가 RANA를 만들고, member를 주어진 동작만 가진 역할로 넣는다 (동작이 없으면 역할 없이).</summary>
    public static async Task<(HttpClient Owner, HttpClient Member, Guid ProjectId, Guid MemberId)> ProjectWithMemberAsync(this RanaApiFactory factory, params ProjectAction[] actions)
    {
        var owner = await factory.SignedInAsync("founder");
        var member = await factory.SignedInAsync("member");
        var memberId = await factory.IdOfAsync("member");
        var project = await owner.CreateProjectAsync("RANA");
        Guid[] roles = actions.Length == 0 ? [] : [(await owner.CreateProjectRoleAsync(project.Id, "tester", actions)).Id];
        await owner.AddMemberAsync(project.Id, memberId, roles);
        return (owner, member, project.Id, memberId);
    }

    public static Task<TaskDetailResponse> CreateTaskAsync(this HttpClient client, Guid projectId, string title, Guid? statusId = null, Guid? assigneeId = null, string? content = null, Guid[]? tagIds = null) =>
        client.PostAsJsonAsync(ProjectTasks(projectId), new { title, statusId, assigneeId, content, tagIds }).ReadAsync<TaskDetailResponse>(HttpStatusCode.Created);

    public static Task<TaskDetailResponse> TaskAsync(this HttpClient client, Guid taskId) => client.GetAsync($"{Tasks}/{taskId}").ReadAsync<TaskDetailResponse>();

    public static Task<TaskListResponse> TasksAsync(this HttpClient client, Guid projectId, string query = "") =>
        client.GetAsync($"{ProjectTasks(projectId)}{query}").ReadAsync<TaskListResponse>();

    /// <summary>그 상태의 작업 제목. 열 안의 순서대로다.</summary>
    public static async Task<string[]> ColumnAsync(this HttpClient client, Guid projectId, Guid statusId) =>
        [.. (await client.TasksAsync(projectId, $"?statusId={statusId}&limit=200")).Tasks.Select(t => t.Title)];

    public static async Task<TaskStatusResponse[]> StatusesAsync(this HttpClient client, Guid projectId) =>
        [.. (await client.GetAsync(Statuses(projectId)).ReadAsync<TaskStatusListResponse>()).Statuses];

    /// <summary>새 프로젝트의 기본 상태 셋.</summary>
    public static async Task<(Guid Todo, Guid InProgress, Guid Done)> DefaultStatusesAsync(this HttpClient client, Guid projectId)
    {
        var statuses = await client.StatusesAsync(projectId);
        Assert.Equal([TaskStatusCategory.Todo, TaskStatusCategory.InProgress, TaskStatusCategory.Done], statuses.Select(s => s.Category));
        return (statuses[0].Id, statuses[1].Id, statuses[2].Id);
    }

    public static Task<TaskStatusResponse> CreateStatusAsync(this HttpClient client, Guid projectId, string name, string category = "in_progress") =>
        client.PostAsJsonAsync(Statuses(projectId), new { name, category }).ReadAsync<TaskStatusResponse>(HttpStatusCode.Created);

    public static Task<TagResponse> CreateTagAsync(this HttpClient client, Guid projectId, string name, string? color = null) =>
        client.PostAsJsonAsync(Tags(projectId), new { name, color }).ReadAsync<TagResponse>(HttpStatusCode.Created);

    /// <summary>상태만 옮긴다 (자리는 맨 아래).</summary>
    public static Task<TaskResponse> MoveToAsync(this HttpClient client, Guid taskId, Guid statusId) =>
        client.PutAsJsonAsync(Position(taskId), new { statusId }).ReadAsync<TaskResponse>();

    /// <summary>after의 바로 아래로 옮긴다 (null이면 맨 위).</summary>
    public static Task<TaskResponse> MoveAfterAsync(this HttpClient client, Guid taskId, Guid statusId, Guid? after) =>
        client.PutAsJsonAsync(Position(taskId), new { statusId, afterTaskId = after }).ReadAsync<TaskResponse>();

    /// <summary>최신순이다.</summary>
    public static async Task<TaskHistoryResponse[]> HistoryAsync(this HttpClient client, Guid taskId) =>
        [.. (await client.GetAsync($"{History(taskId)}?limit=200").ReadAsync<TaskHistoryListResponse>()).History];
}
