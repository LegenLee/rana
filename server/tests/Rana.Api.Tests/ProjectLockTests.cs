using System.Net;
using System.Net.Http.Json;
using Rana.Api.Features.Audit;
using Rana.Core.Permissions;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.ProjectTestKit;
using static Rana.Api.Tests.TaskTestKit;

namespace Rana.Api.Tests;

/// <summary>
/// 프로젝트 잠금(ProjectLock)이 겹치는 요청을 실패 없이 한 줄로 세우는지 PostgreSQL에서 본다.
/// 작업을 쉬지 않고 만드는 동안에도 구성원 빼기와 소유권 넘기기가 되어야 하고 (Serializable과 재시도로는 재시도 횟수를 넘겨 500이었다),
/// 구성원을 빼는 순간 생긴 권한도 없어진 기록이 빠지지 않아야 한다.
/// 잠금을 거치는 서비스는 유니크 위반이나 동시성 예외를 따로 받지 않으므로, 잠금이 빠지면 여기서 500으로 드러난다.
/// </summary>
public sealed class ProjectLockTests : IDisposable
{
    private const int Writers = 5;

    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    /// <summary>작업 만들기를 여럿이 쉬지 않고 하는 동안 work를 돌린다. 만들기도 모두 성공해야 한다.</summary>
    private static async Task WhileTasksAreCreatedAsync(HttpClient client, Guid projectId, Func<Task> work)
    {
        using var stop = new CancellationTokenSource();
        using var started = new SemaphoreSlim(0);
        var writers = Enumerable.Range(0, Writers).Select(async _ =>
        {
            do
            {
                await client.CreateTaskAsync(projectId, "작업");
                started.Release();
            }
            while (!stop.IsCancellationRequested);
        }).ToList();
        try
        {
            // 모두 한 번씩은 만든 뒤에 시작한다.
            for (var i = 0; i < Writers; i++)
            {
                Assert.True(await started.WaitAsync(TimeSpan.FromSeconds(30)), "The writers did not start.");
            }

            await work();
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(writers);
        }
    }

    [PostgresFact]
    public async Task Members_can_be_removed_while_tasks_are_created()
    {
        var (owner, _, projectId, memberId) = await _factory.ProjectWithMemberAsync();

        await WhileTasksAreCreatedAsync(owner, projectId, async () =>
        {
            for (var i = 0; i < 20; i++)
            {
                Assert.Equal((HttpStatusCode.NoContent, null), await owner.DeleteAsync($"{Members(projectId)}/{memberId}").OutcomeAsync());
                await owner.AddMemberAsync(projectId, memberId);
            }
        });
    }

    [PostgresFact]
    public async Task Ownership_can_be_handed_over_while_tasks_are_created()
    {
        var (owner, _, projectId, memberId) = await _factory.ProjectWithMemberAsync();
        var ownerId = await _factory.IdOfAsync("founder");
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);

        await WhileTasksAreCreatedAsync(owner, projectId, async () =>
        {
            for (var i = 0; i < 20; i++)
            {
                var receiver = i % 2 == 0 ? memberId : ownerId;
                Assert.Equal((HttpStatusCode.NoContent, null), await admin.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = receiver }).OutcomeAsync());
                Assert.Equal(receiver, (await admin.ProjectAsync(projectId)).Owner.Id);
            }
        });
    }

    /// <summary>받는 사람이 구성원인지 본 뒤 그 사람이 빠지면, 구성원이 아닌 소유자가 생긴다.</summary>
    [PostgresFact]
    public async Task The_owner_is_always_a_member()
    {
        var (_, _, projectId, memberId) = await _factory.ProjectWithMemberAsync();
        var ownerId = await _factory.IdOfAsync("founder");
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);
        Task<(HttpStatusCode Status, string? Code)> HandOverAsync(Guid userId) => admin.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId }).OutcomeAsync();

        for (var round = 0; round < 30; round++)
        {
            var handOver = HandOverAsync(memberId);
            var removal = admin.DeleteAsync($"{Members(projectId)}/{memberId}").OutcomeAsync();
            var outcome = (await handOver, await removal);

            // 먼저 잠근 쪽이 되고, 나중 것은 바뀐 것을 보고 거절된다.
            if ((await admin.ProjectAsync(projectId)).Owner.Id == memberId)
            {
                Assert.Equal(((HttpStatusCode.NoContent, null), (HttpStatusCode.Conflict, "project_owner_cannot_leave")), outcome);
                Assert.Contains(await admin.MembersAsync(projectId), m => m.User.Id == memberId && m.IsOwner);
                Assert.Equal((HttpStatusCode.NoContent, null), await HandOverAsync(ownerId));
            }
            else
            {
                Assert.Equal(((HttpStatusCode.BadRequest, "project_owner_not_member"), (HttpStatusCode.NoContent, null)), outcome);
                await admin.AddMemberAsync(projectId, memberId);
            }
        }
    }

    /// <summary>같은 요청 넷을 한꺼번에 보내면 하나만 되고 나머지 셋은 refused로 거절된다.</summary>
    private static Task AssertOnceAsync(Func<Task<HttpResponseMessage>> request, HttpStatusCode success, HttpStatusCode refused, string code) =>
        AssertOnceAsync([request, request, request, request], success, refused, code);

    private static async Task AssertOnceAsync(IReadOnlyList<Func<Task<HttpResponseMessage>>> requests, HttpStatusCode success, HttpStatusCode refused, string code)
    {
        var outcomes = await Task.WhenAll(requests.Select(request => request().OutcomeAsync()));
        Assert.Single(outcomes, o => o == (success, null));
        Assert.Equal(requests.Count - 1, outcomes.Count(o => o == (refused, code)));
    }

    /// <summary>같은 것을 한꺼번에 더하거나 지우면 하나만 되고, 나머지는 500이 아니라 이미 있다거나 없다는 답을 받는다.</summary>
    [PostgresFact]
    public async Task Doing_the_same_thing_at_once_succeeds_once()
    {
        var (owner, _, projectId, memberId) = await _factory.ProjectWithMemberAsync();

        for (var round = 0; round < 10; round++)
        {
            (await owner.DeleteAsync($"{Members(projectId)}/{memberId}")).EnsureSuccessStatusCode();
            await AssertOnceAsync(() => owner.PostAsJsonAsync(Members(projectId), new { userId = memberId }), HttpStatusCode.Created, HttpStatusCode.Conflict, "project_member_exists");

            await AssertOnceAsync(() => owner.PostAsJsonAsync(MemberTags(projectId), new { name = "FE" }), HttpStatusCode.Created, HttpStatusCode.Conflict, "member_tag_name_taken");
            var tag = Assert.Single((await owner.GetAsync(MemberTags(projectId)).ReadAsync<Features.MemberTags.MemberTagListResponse>()).Tags);
            (await owner.PostAsync($"{Members(projectId)}/{memberId}/member-tags/{tag.Id}", null)).EnsureSuccessStatusCode();
            await AssertOnceAsync(() => owner.DeleteAsync($"{MemberTags(projectId)}/{tag.Id}"), HttpStatusCode.NoContent, HttpStatusCode.NotFound, "member_tag_not_found");

            await AssertOnceAsync(
                () => owner.PostAsJsonAsync(ProjectRoles(projectId), new { name = "writer", actions = new[] { ProjectActions.TaskCreate.Key } }),
                HttpStatusCode.Created,
                HttpStatusCode.Conflict,
                "role_name_taken");
            var role = Assert.Single(await owner.ProjectRolesAsync(projectId), r => r.Name == "writer");
            await AssertOnceAsync(() => owner.DeleteAsync($"{ProjectRoles(projectId)}/{role.Id}"), HttpStatusCode.NoContent, HttpStatusCode.NotFound, "role_not_found");
        }
    }

    /// <summary>작업과 그 설정도 같다. 여럿을 한꺼번에 같은 이름으로 바꾸거나, 한 작업을 한꺼번에 고치고 버려도 하나만 된다.</summary>
    [PostgresFact]
    public async Task Doing_the_same_task_work_at_once_succeeds_once()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var lists = new[]
        {
            (Url: MemberTags(projectId), Taken: "member_tag_name_taken", NotFound: "member_tag_not_found"),
            (Url: Tags(projectId), Taken: "tag_name_taken", NotFound: "tag_not_found"),
            (Url: Statuses(projectId), Taken: "status_name_taken", NotFound: "status_not_found"),
        };

        for (var round = 0; round < 10; round++)
        {
            foreach (var (url, taken, notFound) in lists)
            {
                // 만드는 데 분류가 필요한 것은 상태뿐이고, 나머지는 모르는 필드를 흘려 넘긴다.
                Task<HttpResponseMessage> CreateAsync(string name) => owner.PostAsJsonAsync(url, new { name, category = "todo" });
                await AssertOnceAsync(() => CreateAsync("same"), HttpStatusCode.Created, HttpStatusCode.Conflict, taken);

                var ids = new List<Guid>();
                for (var i = 0; i < 4; i++)
                {
                    ids.Add((await CreateAsync($"{i}").ReadAsync<Created>(HttpStatusCode.Created)).Id);
                }

                await AssertOnceAsync(
                    [.. ids.Select(id => (Func<Task<HttpResponseMessage>>)(() => owner.PatchAsJsonAsync($"{url}/{id}", new { name = "renamed" })))],
                    HttpStatusCode.OK,
                    HttpStatusCode.Conflict,
                    taken);
                foreach (var id in ids)
                {
                    await AssertOnceAsync(() => owner.DeleteAsync($"{url}/{id}"), HttpStatusCode.NoContent, HttpStatusCode.NotFound, notFound);
                }

                var same = (await owner.GetFromJsonAsync<Dictionary<string, List<Named>>>(url, TestHttp.Json))!.Values.Single().Single(x => x.Name == "same");
                (await owner.DeleteAsync($"{url}/{same.Id}")).EnsureSuccessStatusCode();
            }

            var task = await owner.CreateTaskAsync(projectId, "하나");
            await AssertOnceAsync(() => owner.PatchAsJsonAsync($"{Tasks}/{task.Id}", new { version = 0, title = "새 제목" }), HttpStatusCode.OK, HttpStatusCode.Conflict, "task_changed");

            // 태그 붙이기는 이미 붙어 있어도 된 것으로 답하지만, 이력은 하나다.
            var tag = await owner.CreateTagAsync(projectId, $"tag {round}");
            var attached = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => owner.PostAsync($"{Tasks}/{task.Id}/tags/{tag.Id}", null).OutcomeAsync()));
            Assert.All(attached, outcome => Assert.Equal((HttpStatusCode.NoContent, null), outcome));
            Assert.Single(await owner.HistoryAsync(task.Id), h => h.Field == "tag_added");

            await AssertOnceAsync(() => owner.DeleteAsync($"{Tasks}/{task.Id}"), HttpStatusCode.NoContent, HttpStatusCode.Conflict, "task_in_trash");
        }
    }

    private sealed record Created(Guid Id);

    private sealed record Named(Guid Id, string Name);

    /// <summary>
    /// 역할을 지우려고 읽은 뒤 누가 이름을 바꾸려 해도, 삭제 기록의 이름은 지워질 때의 이름이다.
    /// 지우기가 역할을 읽은 직후에 이름 바꾸기를 보내고 잠시 기다린다: 잠금이 있으면 바꾸기가 기다리다 404가 되고, 없으면 그사이 바뀐다.
    /// </summary>
    [PostgresFact]
    public async Task A_deleted_role_is_recorded_with_its_last_name()
    {
        // 지우는 사람을 찾는 조회는 역할을 읽은 바로 다음에 한 번 있다.
        var rename = new RunBeforeQueryInterceptor(Sql("AND p.role_id = @roleId"));
        using var factory = new RanaApiFactory(services: With(rename));
        var (owner, _, projectId, memberId) = await factory.ProjectWithMemberAsync();
        var role = await owner.CreateProjectRoleAsync(projectId, "writer", ProjectActions.TaskCreate);
        (await owner.PostAsync($"{Members(projectId)}/{memberId}/roles/{role.Id}", null)).EnsureSuccessStatusCode();
        var renamed = Task.FromResult<(HttpStatusCode Status, string? Code)>(default);

        rename.Work = async () =>
        {
            renamed = owner.PatchAsJsonAsync($"{ProjectRoles(projectId)}/{role.Id}", new { version = role.Version, name = "renamed" }).OutcomeAsync();
            await Task.WhenAny(renamed, Task.Delay(TimeSpan.FromSeconds(2)));
        };
        Assert.Equal((HttpStatusCode.NoContent, null), await owner.DeleteAsync($"{ProjectRoles(projectId)}/{role.Id}").OutcomeAsync());

        Assert.Null(rename.Work);
        Assert.Equal((HttpStatusCode.NotFound, "role_not_found"), await renamed);
        Assert.Empty(await factory.LogsAsync(AuditEvents.ProjectRoleUpdated));
        Assert.Equal("writer", DetailsOf(Assert.Single(await factory.LogsAsync(AuditEvents.ProjectRoleDeleted))).GetProperty("name").GetString());
        Assert.Equal("writer", DetailsOf(Assert.Single(await factory.LogsAsync(AuditEvents.ProjectRoleUnassigned))).GetProperty("roleName").GetString());
    }

    /// <summary>작업을 만드는 사이에 그 작업이 쓸 상태, 태그, 담당자가 사라져도 만들어지거나 까닭을 밝혀 거절될 뿐이다 (잠금이 없으면 FK 위반으로 500이다).</summary>
    [PostgresFact]
    public async Task Tasks_created_while_what_they_use_goes_away_are_made_or_refused()
    {
        var (owner, _, projectId, memberId) = await _factory.ProjectWithMemberAsync();
        var refusals = new string?[] { null, "status_unknown", "tag_unknown", "task_assignee_not_member" };
        for (var round = 0; round < 20; round++)
        {
            var status = await owner.CreateStatusAsync(projectId, $"status {round}");
            var tag = await owner.CreateTagAsync(projectId, $"tag {round}");

            var creating = Enumerable.Range(0, 6)
                .Select(i => owner.PostAsJsonAsync(ProjectTasks(projectId), new { title = $"{i}", statusId = status.Id, tagIds = new[] { tag.Id }, assigneeId = memberId }).OutcomeAsync())
                .ToList();
            var removing = new[]
            {
                owner.DeleteAsync($"{Statuses(projectId)}/{status.Id}?trashTasks=true").OutcomeAsync(),
                owner.DeleteAsync($"{Tags(projectId)}/{tag.Id}").OutcomeAsync(),
                owner.DeleteAsync($"{Members(projectId)}/{memberId}").OutcomeAsync(),
            };

            Assert.All(await Task.WhenAll(removing), outcome => Assert.Equal((HttpStatusCode.NoContent, null), outcome));
            Assert.All(await Task.WhenAll(creating), outcome => Assert.Equal((outcome.Code is null ? HttpStatusCode.Created : HttpStatusCode.BadRequest, true), (outcome.Status, refusals.Contains(outcome.Code))));
            await owner.AddMemberAsync(projectId, memberId);
        }

        // 만들어진 작업의 담당자는 구성원이 빠질 때 모두 비워졌다.
        Assert.False(await _factory.QueryDbAsync(db => db.Tasks.Any(t => t.AssigneeId != null)));
    }

    /// <summary>카드와 열을 한꺼번에 같은 자리로 옮겨도 모두 성공하고, 정렬 키가 겹치지 않는다 (겹치면 그 사이에 끼워 넣을 수 없다).</summary>
    [PostgresFact]
    public async Task Cards_and_columns_moved_at_once_get_their_own_places()
    {
        var (owner, _, projectId, _) = await _factory.ProjectWithMemberAsync();
        var (todo, inProgress, _) = await owner.DefaultStatusesAsync(projectId);
        await owner.CreateStatusAsync(projectId, "검토 중");
        await owner.CreateStatusAsync(projectId, "배포 대기");
        var tasks = new List<Guid>();
        for (var i = 0; i < 12; i++)
        {
            tasks.Add((await owner.CreateTaskAsync(projectId, $"{i}")).Id);
        }

        for (var round = 0; round < 10; round++)
        {
            var to = round % 2 == 0 ? inProgress : todo;
            await Task.WhenAll(tasks.Select(id => owner.MoveAfterAsync(id, to, null)));

            var keys = await _factory.QueryDbAsync(db => db.Tasks.Where(t => t.StatusId == to).Select(t => t.SortKey).ToList());
            Assert.Equal(tasks.Count, keys.Distinct().Count());

            var statuses = await owner.StatusesAsync(projectId);
            var moves = await Task.WhenAll(statuses.Skip(1).Select(s => owner.PutAsJsonAsync($"{Statuses(projectId)}/{s.Id}/position", new { afterStatusId = (Guid?)null }).OutcomeAsync()));
            Assert.All(moves, outcome => Assert.Equal((HttpStatusCode.NoContent, null), outcome));
            Assert.Equal(statuses.Length, (await _factory.QueryDbAsync(db => db.TaskStatuses.Select(s => s.SortKey).ToList())).Distinct().Count());
        }
    }

    /// <summary>빼기, 배정, 임명, 역할 삭제, 태그 붙이기가 한꺼번에 와도 생긴 권한마다 없어진 기록이 하나씩 있다.</summary>
    [PostgresFact]
    public async Task Every_grant_made_while_a_member_is_removed_has_its_revocation()
    {
        var (owner, _, projectId, memberId) = await _factory.ProjectWithMemberAsync();
        var member = $"{Members(projectId)}/{memberId}";
        for (var round = 0; round < 30; round++)
        {
            var kept = await owner.CreateProjectRoleAsync(projectId, $"kept {round}", ProjectActions.TaskCreate);
            var deleted = await owner.CreateProjectRoleAsync(projectId, $"deleted {round}", ProjectActions.TaskCreate);
            var tag = await owner.CreateMemberTagAsync(projectId, $"tag {round}");

            // 시작을 조금씩 엇갈려 여러 순서로 겹치게 한다.
            async Task<HttpStatusCode> AfterAsync(int milliseconds, Func<Task<HttpResponseMessage>> request)
            {
                await Task.Delay(milliseconds);
                return (await request()).StatusCode;
            }

            var outcomes = await Task.WhenAll(
                AfterAsync(0, () => owner.PostAsync($"{member}/roles/{kept.Id}", null)),
                AfterAsync(round % 4, () => owner.PostAsync($"{member}/roles/{deleted.Id}", null)),
                AfterAsync(round % 3, () => owner.PutAsync($"{member}/admin", null)),
                AfterAsync(round % 5, () => owner.PostAsync($"{member}/member-tags/{tag.Id}", null)),
                AfterAsync(round % 6, () => owner.DeleteAsync($"{ProjectRoles(projectId)}/{deleted.Id}")),
                AfterAsync(round % 7, () => owner.DeleteAsync(member)));

            // 먼저 빠졌거나 지워졌으면 404다.
            Assert.All(outcomes, status => Assert.Contains(status, new[] { HttpStatusCode.NoContent, HttpStatusCode.NotFound }));
            await owner.AddMemberAsync(projectId, memberId);
        }

        async Task<List<Guid>> RolesOfAsync(string @event) =>
            [.. (await _factory.LogsAsync(@event)).Select(l => DetailsOf(l).GetProperty("roleId").GetGuid()).Order()];
        var granted = await RolesOfAsync(AuditEvents.ProjectRoleAssigned);
        Assert.NotEmpty(granted);
        Assert.Equal(granted, await RolesOfAsync(AuditEvents.ProjectRoleUnassigned));
        Assert.Equal((await _factory.LogsAsync(AuditEvents.ProjectAdminAppointed)).Count, (await _factory.LogsAsync(AuditEvents.ProjectAdminDismissed)).Count);
    }
}
