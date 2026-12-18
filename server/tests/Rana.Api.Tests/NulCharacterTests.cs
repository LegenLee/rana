using System.Net;
using System.Net.Http.Json;
using static Rana.Api.Tests.ProjectTestKit;
using static Rana.Api.Tests.TaskTestKit;

namespace Rana.Api.Tests;

/// <summary>NUL이 든 글자는 어디로 들어왔든 400이고, 아무것도 저장하지 않는다 (NulCharacterInterceptor). PostgreSQL의 text는 NUL을 담지 못한다.</summary>
public sealed class NulCharacterTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Text_with_a_nul_character_is_refused_wherever_it_comes_in()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var task = await owner.CreateTaskAsync(projectId, "하나", content: "본문");

        Dictionary<string, Func<Task<HttpResponseMessage>>> requests = new()
        {
            ["task title"] = () => owner.PostAsJsonAsync(ProjectTasks(projectId), new { title = "a\0b" }),
            ["task content"] = () => owner.PostAsJsonAsync(ProjectTasks(projectId), new { title = "a", content = "a\0b" }),
            ["task edit"] = () => owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, content = "a\0b" }),
            ["task search"] = () => owner.GetAsync($"{ProjectTasks(projectId)}?search=a%00b"),
            ["user search"] = () => owner.GetAsync("/api/v1/users?search=a%00b"),
            ["tag"] = () => owner.PostAsJsonAsync(Tags(projectId), new { name = "a\0b" }),
            ["status"] = () => owner.PostAsJsonAsync(Statuses(projectId), new { name = "a\0b", category = "todo" }),
            ["member tag"] = () => owner.PostAsJsonAsync(MemberTags(projectId), new { name = "a\0b" }),
            ["project role"] = () => owner.PostAsJsonAsync(ProjectRoles(projectId), new { name = "a\0b", actions = Array.Empty<string>() }),
            ["project"] = () => owner.PostAsJsonAsync(Projects, new { key = "NUL", name = "a\0b" }),
            ["login"] = () => _factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { username = "a\0b", password = PermissionTestKit.Password, client = "web" }),
        };
        foreach (var (name, request) in requests)
        {
            Assert.Equal((name, (HttpStatusCode.BadRequest, "invalid_request")), (name, await request().OutcomeAsync()));
        }

        Assert.Equal("본문", (await owner.TaskAsync(task.Id)).Content);
        // 저장하다 거절된 작업이 번호를 쓰지 않는다.
        Assert.Equal("RANA-2", (await owner.CreateTaskAsync(projectId, "둘")).Number);
    }
}
