using System.Net;
using System.Net.Http.Json;
using Rana.Api.Features.MemberTags;
using Rana.Api.Features.ProjectMembers;
using Rana.Api.Features.ProjectRoles;
using Rana.Api.Features.Projects;
using Rana.Core.Permissions;

namespace Rana.Api.Tests;

/// <summary>프로젝트 API 테스트가 함께 쓰는 도우미. 경로와 만들기, 넣기 같은 준비 단계를 줄인다.</summary>
internal static class ProjectTestKit
{
    public const string Projects = "/api/v1/projects";

    public static string Members(Guid projectId) => $"{Projects}/{projectId}/members";

    public static string ProjectRoles(Guid projectId) => $"{Projects}/{projectId}/roles";

    public static string MemberTags(Guid projectId) => $"{Projects}/{projectId}/member-tags";

    public static async Task<ProjectDetailResponse> CreateProjectAsync(this HttpClient client, string key, string? name = null)
    {
        var response = await client.PostAsJsonAsync(Projects, new { key, name = name ?? key });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProjectDetailResponse>(TestHttp.Json))!;
    }

    public static async Task<ProjectDetailResponse> ProjectAsync(this HttpClient client, Guid projectId) =>
        (await client.GetFromJsonAsync<ProjectDetailResponse>($"{Projects}/{projectId}", TestHttp.Json))!;

    public static async Task<ProjectMemberResponse> AddMemberAsync(this HttpClient client, Guid projectId, Guid userId, Guid[]? roleIds = null, bool isProjectAdmin = false)
    {
        var response = await client.PostAsJsonAsync(Members(projectId), new { userId, roleIds, isProjectAdmin });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProjectMemberResponse>(TestHttp.Json))!;
    }

    public static async Task<ProjectMemberResponse[]> MembersAsync(this HttpClient client, Guid projectId) =>
        (await client.GetFromJsonAsync<ProjectMemberListResponse>(Members(projectId), TestHttp.Json))!.Members.ToArray();

    public static async Task<ProjectRoleResponse> CreateProjectRoleAsync(this HttpClient client, Guid projectId, string name, params ProjectAction[] actions)
    {
        var response = await client.PostAsJsonAsync(ProjectRoles(projectId), new { name, actions = actions.Select(a => a.Key) });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProjectRoleResponse>(TestHttp.Json))!;
    }

    public static async Task<ProjectRoleResponse[]> ProjectRolesAsync(this HttpClient client, Guid projectId) =>
        (await client.GetFromJsonAsync<ProjectRoleListResponse>(ProjectRoles(projectId), TestHttp.Json))!.Roles.ToArray();

    public static async Task<MemberTagResponse> CreateMemberTagAsync(this HttpClient client, Guid projectId, string name, string? color = null)
    {
        var response = await client.PostAsJsonAsync(MemberTags(projectId), new { name, color });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MemberTagResponse>(TestHttp.Json))!;
    }

    /// <summary>상태 코드와 문제 코드를 함께 본다 (성공이면 코드는 null).</summary>
    public static async Task<(HttpStatusCode Status, string? Code)> OutcomeAsync(this Task<HttpResponseMessage> request)
    {
        var response = await request;
        return (response.StatusCode, response.IsSuccessStatusCode ? null : await TestHttp.ProblemCodeAsync(response));
    }
}
