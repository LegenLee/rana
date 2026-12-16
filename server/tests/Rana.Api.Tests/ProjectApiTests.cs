using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Projects;
using Rana.Api.Features.Users;
using Rana.Api.Localization;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.ProjectTestKit;

namespace Rana.Api.Tests;

/// <summary>프로젝트 만들기, 읽기, 고치기, 휴지통, 소유권 넘기기, 그리고 사용자 찾기.</summary>
public sealed class ProjectApiTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    /// <summary>founder가 RANA를 만들고, member를 역할 없이 넣는다.</summary>
    private async Task<(HttpClient Owner, HttpClient Member, Guid ProjectId)> ProjectWithMemberAsync()
    {
        var owner = await _factory.SignedInAsync("founder");
        var member = await _factory.SignedInAsync("member");
        var project = await owner.CreateProjectAsync("RANA");
        await owner.AddMemberAsync(project.Id, await _factory.IdOfAsync("member"));
        return (owner, member, project.Id);
    }

    // ── 만들기 ──

    [Fact]
    public async Task The_creator_owns_the_project_with_default_roles_and_statuses()
    {
        var owner = await _factory.SignedInAsync("founder");
        var ownerId = await _factory.IdOfAsync("founder");
        var catalog = _factory.Services.GetRequiredService<MessageCatalog>();

        var project = await owner.CreateProjectAsync(" rana ", "  라나  ");

        Assert.Equal(("RANA", "라나", ownerId), (project.Key, project.Name, project.Owner.Id));
        Assert.True(project.Me.IsOwner);
        Assert.True(project.Me.CanManage);
        Assert.Equal(ProjectActions.All.Select(a => a.Key), project.Me.Actions);

        var member = Assert.Single(await owner.MembersAsync(project.Id));
        Assert.Equal((ownerId, true), (member.User.Id, member.IsOwner));

        var roles = await owner.ProjectRolesAsync(project.Id);
        var memberRole = Assert.Single(roles, r => r.Name == catalog.Get(catalog.DefaultLocale, "projects.defaultRoles.member"));
        Assert.Equal(
            [ProjectActions.TaskCreate.Key, ProjectActions.TaskUpdate.Key, ProjectActions.TaskChangeStatus.Key, ProjectActions.TaskDelete.Key, ProjectActions.CommentCreate.Key, ProjectActions.TagCreate.Key],
            memberRole.Actions);
        var viewer = Assert.Single(roles, r => r.Name == catalog.Get(catalog.DefaultLocale, "projects.defaultRoles.viewer"));
        Assert.Empty(viewer.Actions);

        var statuses = await _factory.QueryDbAsync(db => db.TaskStatuses.Where(s => s.ProjectId == project.Id).OrderBy(s => s.SortKey).ToList());
        Assert.Equal([TaskStatusCategory.Todo, TaskStatusCategory.InProgress, TaskStatusCategory.Done], statuses.Select(s => s.Category));
        Assert.Equal(catalog.Get(catalog.DefaultLocale, "projects.defaultStatuses.done"), statuses[2].Name);

        var created = Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectCreated));
        Assert.Equal((AuditTargets.Project, project.Id, project.Id, ownerId), (created.TargetType, created.TargetId, created.ProjectId, created.ActorId));
        Assert.Equal("RANA", DetailsOf(created).GetProperty("key").GetString());
        Assert.Equal(2, DetailsOf(created).GetProperty("roles").GetArrayLength());
        Assert.Equal(3, DetailsOf(created).GetProperty("statuses").GetArrayLength());
    }

    [Theory]
    [InlineData("", "project_key_empty")]
    [InlineData("   ", "project_key_empty")]
    [InlineData("R", "project_key_invalid")]
    [InlineData("1RANA", "project_key_invalid")]
    [InlineData("RA-NA", "project_key_invalid")]
    [InlineData("라나", "project_key_invalid")]
    [InlineData("ıx", "project_key_invalid")] // 점 없는 i는 대문자로 바꾸면 ASCII I가 되지만, ASCII가 아니라 받지 않는다.
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456", "project_key_invalid")] // 33자
    public async Task Keys_must_be_two_to_thirty_two_ascii_letters_and_digits(string key, string code)
    {
        var owner = await _factory.SignedInAsync("founder");

        Assert.Equal((HttpStatusCode.BadRequest, code), await owner.PostAsJsonAsync(Projects, new { key, name = "x" }).OutcomeAsync());
        Assert.Equal(0, await _factory.QueryDbAsync(db => db.Projects.Count()));
    }

    [Fact]
    public async Task A_thirty_two_character_key_fits()
    {
        var owner = await _factory.SignedInAsync("founder");

        var project = await owner.CreateProjectAsync("abcdefghijklmnopqrstuvwxyz012345");

        Assert.Equal("ABCDEFGHIJKLMNOPQRSTUVWXYZ012345", project.Key);
    }

    [Fact]
    public async Task Names_and_descriptions_are_checked()
    {
        var owner = await _factory.SignedInAsync("founder");

        Assert.Equal((HttpStatusCode.BadRequest, "project_name_empty"), await owner.PostAsJsonAsync(Projects, new { key = "RANA", name = "  " }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "project_name_too_long"), await owner.PostAsJsonAsync(Projects, new { key = "RANA", name = new string('가', 257) }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "project_description_too_long"), await owner.PostAsJsonAsync(Projects, new { key = "RANA", name = "x", description = new string('가', 1025) }).OutcomeAsync());
    }

    [Fact]
    public async Task Keys_are_unique_even_against_projects_in_the_trash()
    {
        var owner = await _factory.SignedInAsync("founder");
        var project = await owner.CreateProjectAsync("RANA");
        (await owner.DeleteAsync($"{Projects}/{project.Id}")).EnsureSuccessStatusCode();

        Assert.Equal((HttpStatusCode.Conflict, "project_key_taken"), await owner.PostAsJsonAsync(Projects, new { key = "rana", name = "again" }).OutcomeAsync());
    }

    [Fact]
    public async Task Creating_needs_the_project_create_action()
    {
        var nobody = await _factory.SignedInAsync("nobody", roleIds: []);

        Assert.Equal((HttpStatusCode.Forbidden, "permission_denied"), await nobody.PostAsJsonAsync(Projects, new { key = "RANA", name = "x" }).OutcomeAsync());
    }

    // ── 목록과 읽기 ──

    [Fact]
    public async Task The_list_has_only_my_projects_even_for_admins()
    {
        var (owner, member, projectId) = await ProjectWithMemberAsync();
        await owner.CreateProjectAsync("SOLO");
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);
        var outsider = await _factory.SignedInAsync("outsider");

        Assert.Equal(["RANA", "SOLO"], (await owner.GetFromJsonAsync<ProjectListResponse>(Projects, TestHttp.Json))!.Projects.Select(p => p.Key));
        Assert.Equal(["RANA"], (await member.GetFromJsonAsync<ProjectListResponse>(Projects, TestHttp.Json))!.Projects.Select(p => p.Key));
        Assert.Empty((await outsider.GetFromJsonAsync<ProjectListResponse>(Projects, TestHttp.Json))!.Projects);
        Assert.Empty((await admin.GetFromJsonAsync<ProjectListResponse>(Projects, TestHttp.Json))!.Projects);

        (await owner.DeleteAsync($"{Projects}/{projectId}")).EnsureSuccessStatusCode();
        var all = (await admin.GetFromJsonAsync<AdminProjectListResponse>("/api/v1/admin/projects", TestHttp.Json))!;
        Assert.Equal(2, all.Total);
        Assert.Equal(["RANA", "SOLO"], all.Projects.Select(p => p.Key));
        Assert.NotNull(all.Projects[0].DeletedAt);
        var trash = (await admin.GetFromJsonAsync<AdminProjectListResponse>("/api/v1/admin/projects?trashed=true&search=ran", TestHttp.Json))!;
        Assert.Equal(["RANA"], trash.Projects.Select(p => p.Key));
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/projects")).StatusCode);
    }

    [Fact]
    public async Task The_trash_list_has_projects_I_can_restore()
    {
        var (owner, member, projectId) = await ProjectWithMemberAsync();
        var deputy = await _factory.SignedInAsync("deputy");
        await owner.AddMemberAsync(projectId, await _factory.IdOfAsync("deputy"), isProjectAdmin: true);
        (await owner.DeleteAsync($"{Projects}/{projectId}")).EnsureSuccessStatusCode();

        Assert.Empty((await owner.GetFromJsonAsync<ProjectListResponse>(Projects, TestHttp.Json))!.Projects);
        Assert.Equal(["RANA"], (await owner.GetFromJsonAsync<ProjectListResponse>($"{Projects}?trashed=true", TestHttp.Json))!.Projects.Select(p => p.Key));
        Assert.Equal(["RANA"], (await deputy.GetFromJsonAsync<ProjectListResponse>($"{Projects}?trashed=true", TestHttp.Json))!.Projects.Select(p => p.Key));
        Assert.Empty((await member.GetFromJsonAsync<ProjectListResponse>($"{Projects}?trashed=true", TestHttp.Json))!.Projects);
    }

    [Fact]
    public async Task Members_read_the_project_with_their_actions_and_outsiders_get_404()
    {
        var (owner, member, projectId) = await ProjectWithMemberAsync();
        var writer = await owner.CreateProjectRoleAsync(projectId, "writer", ProjectActions.TaskCreate);
        (await owner.PostAsync($"{Members(projectId)}/{await _factory.IdOfAsync("member")}/roles/{writer.Id}", null)).EnsureSuccessStatusCode();
        var outsider = await _factory.SignedInAsync("outsider");
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);

        var seen = await member.ProjectAsync(projectId);
        Assert.Equal((false, false), (seen.Me.IsOwner, seen.Me.CanManage));
        Assert.Equal([ProjectActions.TaskCreate.Key], seen.Me.Actions);
        Assert.Equal((HttpStatusCode.NotFound, "project_not_found"), await outsider.GetAsync($"{Projects}/{projectId}").OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "project_not_found"), await member.GetAsync($"{Projects}/{Guid.CreateVersion7()}").OutcomeAsync());
        Assert.True((await admin.ProjectAsync(projectId)).Me.CanManage);
    }

    // ── 고치기 ──

    [Fact]
    public async Task Editing_needs_the_project_update_action()
    {
        var (owner, member, projectId) = await ProjectWithMemberAsync();

        Assert.Equal((HttpStatusCode.Forbidden, "permission_denied"), await member.PatchAsJsonAsync($"{Projects}/{projectId}", new { name = "x" }).OutcomeAsync());

        var editor = await owner.CreateProjectRoleAsync(projectId, "editor", ProjectActions.ProjectUpdate);
        (await owner.PostAsync($"{Members(projectId)}/{await _factory.IdOfAsync("member")}/roles/{editor.Id}", null)).EnsureSuccessStatusCode();
        var response = await member.PatchAsJsonAsync($"{Projects}/{projectId}", new { name = "  새 이름 ", description = "설명" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var project = (await response.Content.ReadFromJsonAsync<ProjectDetailResponse>(TestHttp.Json))!;
        Assert.Equal(("새 이름", "설명"), (project.Name, project.Description));
        var changes = DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectUpdated))).GetProperty("changes");
        Assert.Equal(("RANA", "새 이름"), (changes.GetProperty("name").GetProperty("before").GetString(), changes.GetProperty("name").GetProperty("after").GetString()));
    }

    [Fact]
    public async Task Edits_reject_keys_and_empty_names_and_null_clears_the_description()
    {
        var owner = await _factory.SignedInAsync("founder");
        var project = await owner.CreateProjectAsync("RANA");
        (await owner.PatchAsJsonAsync($"{Projects}/{project.Id}", new { description = "설명" })).EnsureSuccessStatusCode();

        Assert.Equal((HttpStatusCode.BadRequest, "project_key_not_editable"), await owner.PatchAsJsonAsync($"{Projects}/{project.Id}", new { key = "OTHER" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.BadRequest, "project_name_empty"), await owner.PatchAsJsonAsync($"{Projects}/{project.Id}", new { name = (string?)null }).OutcomeAsync());
        (await owner.PatchAsJsonAsync($"{Projects}/{project.Id}", new { description = (string?)null })).EnsureSuccessStatusCode();
        (await owner.PatchAsJsonAsync($"{Projects}/{project.Id}", new { name = "RANA" })).EnsureSuccessStatusCode();

        Assert.Null((await owner.ProjectAsync(project.Id)).Description);
        Assert.Equal(2, (await _factory.LogsAsync(AuditEvents.ProjectUpdated)).Count);
    }

    /// <summary>이름과 설명을 최대 길이로 바꾸는 기록도 상한에 든다 (한글은 JSON에서 글자마다 6자로 늘어난다).</summary>
    [Fact]
    public async Task The_largest_project_change_fits_in_one_record()
    {
        var owner = await _factory.SignedInAsync("founder");
        var response = await owner.PostAsJsonAsync(Projects, new { key = "RANA", name = new string('가', 256), description = new string('나', 1024) });
        var project = (await response.Content.ReadFromJsonAsync<ProjectDetailResponse>(TestHttp.Json))!;

        var patched = await owner.PatchAsJsonAsync($"{Projects}/{project.Id}", new { name = new string('다', 256), description = new string('라', 1024) });

        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
    }

    // ── 휴지통 ──

    [Fact]
    public async Task Only_managers_move_a_project_to_the_trash_and_then_only_restore_or_purge_work()
    {
        var (owner, member, projectId) = await ProjectWithMemberAsync();

        Assert.Equal((HttpStatusCode.Forbidden, "project_admin_required"), await member.DeleteAsync($"{Projects}/{projectId}").OutcomeAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Projects}/{projectId}")).StatusCode);

        Assert.Equal((HttpStatusCode.Conflict, "project_in_trash"), await owner.PatchAsJsonAsync($"{Projects}/{projectId}", new { name = "x" }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "project_in_trash"), await owner.GetAsync(Members(projectId)).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "project_in_trash"), await owner.DeleteAsync($"{Projects}/{projectId}").OutcomeAsync());
        Assert.NotNull((await owner.ProjectAsync(projectId)).DeletedAt);
        Assert.Empty((await owner.ProjectAsync(projectId)).Me.Actions);
        Assert.Equal((HttpStatusCode.NotFound, "project_not_found"), await member.GetAsync($"{Projects}/{projectId}").OutcomeAsync());
        Assert.Equal((HttpStatusCode.NotFound, "project_not_found"), await member.PostAsync($"{Projects}/{projectId}/restore", null).OutcomeAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"{Projects}/{projectId}/restore", null)).StatusCode);
        Assert.Null((await member.ProjectAsync(projectId)).DeletedAt);
        Assert.Equal((HttpStatusCode.Conflict, "project_not_in_trash"), await owner.PostAsync($"{Projects}/{projectId}/restore", null).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Conflict, "project_not_in_trash"), await owner.DeleteAsync($"{Projects}/{projectId}/permanent").OutcomeAsync());

        Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectDeleted));
        Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectRestored));
    }

    /// <summary>작업, 답글이 달린 댓글, 이력, 작업 태그, 구성원 태그까지 딸린 프로젝트도 한 문장으로 지워진다 (상태와 원글의 FK는 NO ACTION).</summary>
    [Fact]
    public async Task Purging_removes_the_project_and_everything_in_it()
    {
        var (owner, _, projectId) = await ProjectWithMemberAsync();
        var ownerId = await _factory.IdOfAsync("founder");
        var memberId = await _factory.IdOfAsync("member");
        var tag = await owner.CreateMemberTagAsync(projectId, "FE");
        (await owner.PostAsync($"{Members(projectId)}/{memberId}/member-tags/{tag.Id}", null)).EnsureSuccessStatusCode();
        await _factory.WithDbAsync(db =>
        {
            var status = db.TaskStatuses.First(s => s.ProjectId == projectId);
            var task = new TaskItem { ProjectId = projectId, Number = 1, StatusId = status.Id, SortKey = "a0", Title = "할 일", AuthorId = ownerId };
            var taskTag = new Tag { ProjectId = projectId, Name = "bug", NormalizedName = "bug" };
            var comment = new TaskComment { TaskId = task.Id, AuthorId = ownerId, Content = "원글" };
            db.AddRange(task, taskTag, comment);
            db.Add(new TaskComment { TaskId = task.Id, ParentId = comment.Id, AuthorId = memberId, Content = "답글" });
            db.Add(new TaskTag { TaskId = task.Id, TagId = taskTag.Id });
            db.Add(new TaskHistory { TaskId = task.Id, ActorId = ownerId, Field = "title", ChangedAt = DateTime.UtcNow });
        });
        (await owner.DeleteAsync($"{Projects}/{projectId}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{Projects}/{projectId}/permanent")).StatusCode);

        Assert.Equal((0, 0, 0, 0, 0), await _factory.QueryDbAsync(db => (db.Projects.Count(), db.ProjectMembers.Count(), db.ProjectRoles.Count(), db.TaskStatuses.Count(), db.Tasks.Count())));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.QueryDbAsync(db => (db.TaskComments.Count(), db.TaskHistory.Count(), db.Tags.Count(), db.ProjectMemberTags.Count(), db.ProjectMemberTagAssignments.Count())));
        var purged = Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectPurged));
        Assert.Equal((projectId, ownerId, "purged"), (purged.ProjectId, purged.ActorId, DetailsOf(purged).GetProperty("cause").GetString()));
        Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectCreated));
        Assert.Equal((HttpStatusCode.NotFound, "project_not_found"), await owner.GetAsync($"{Projects}/{projectId}").OutcomeAsync());
    }

    // ── 소유권 ──

    [Fact]
    public async Task The_owner_hands_over_to_a_member_and_stays_as_project_admin()
    {
        var (owner, member, projectId) = await ProjectWithMemberAsync();
        var ownerId = await _factory.IdOfAsync("founder");
        var memberId = await _factory.IdOfAsync("member");

        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = memberId })).StatusCode);

        var project = await member.ProjectAsync(projectId);
        Assert.Equal((memberId, true), (project.Owner.Id, project.Me.IsOwner));
        var previous = Assert.Single(await owner.MembersAsync(projectId), m => m.User.Id == ownerId);
        Assert.Equal((false, true), (previous.IsOwner, previous.IsProjectAdmin));
        var changed = DetailsOf(Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectOwnerChanged)));
        Assert.Equal((ownerId, memberId), (changed.GetProperty("previousOwnerId").GetGuid(), changed.GetProperty("ownerId").GetGuid()));
        var appointed = Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectAdminAppointed));
        Assert.Equal((ownerId, "owner_changed"), (appointed.TargetId, DetailsOf(appointed).GetProperty("cause").GetString()));

        // 이미 소유자면 할 것이 없다.
        (await member.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = memberId })).EnsureSuccessStatusCode();
        Assert.Single(await _factory.LogsAsync(AuditEvents.ProjectOwnerChanged));
    }

    [Fact]
    public async Task Ownership_goes_only_to_living_members_and_only_owners_and_admins_hand_it_over()
    {
        var (owner, member, projectId) = await ProjectWithMemberAsync();
        var deputy = await _factory.SignedInAsync("deputy");
        var deputyId = await _factory.IdOfAsync("deputy");
        await owner.AddMemberAsync(projectId, deputyId, isProjectAdmin: true);
        await _factory.SignedInAsync("outsider");
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);
        var memberId = await _factory.IdOfAsync("member");
        var ownerIdOf = await _factory.IdOfAsync("founder");

        Assert.Equal((HttpStatusCode.BadRequest, "project_owner_not_member"), await owner.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = await _factory.IdOfAsync("outsider") }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Forbidden, "project_owner_required"), await deputy.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = deputyId }).OutcomeAsync());
        Assert.Equal((HttpStatusCode.Forbidden, "project_owner_required"), await member.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = memberId }).OutcomeAsync());

        await _factory.WithDbAsync(db => db.Users.Single(u => u.Id == memberId).DeletedAt = DateTime.UtcNow);
        Assert.Equal((HttpStatusCode.BadRequest, "project_owner_not_member"), await owner.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = memberId }).OutcomeAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = deputyId })).StatusCode);
        Assert.Equal(deputyId, (await deputy.ProjectAsync(projectId)).Owner.Id);
        Assert.True(Assert.Single(await admin.MembersAsync(projectId), m => m.User.Id == ownerIdOf).IsProjectAdmin);
    }

    /// <summary>
    /// 소유자인지는 트랜잭션 안에서 새로 읽은 값으로 본다. 소유자의 요청이 확인을 지난 뒤 관리자가 먼저 다른 사람에게 넘겼으면,
    /// 이제 소유자가 아닌 사람이 그 결정을 뒤집지 못한다. 트랜잭션이 시작될 때 소유자를 바꿔 그 순서를 만든다.
    /// </summary>
    [Fact]
    public async Task A_former_owner_cannot_undo_a_hand_over_that_landed_first()
    {
        var deputyId = Guid.Empty;
        var takeOver = new RunOnTransactionStartInterceptor("UPDATE projects SET owner_id = $p0 WHERE key = 'RANA'", () => deputyId.ToString().ToUpperInvariant());
        using var factory = new RanaApiFactory(services: With(takeOver));
        var owner = await factory.SignedInAsync("founder");
        await factory.SignedInAsync("deputy");
        await factory.SignedInAsync("member");
        var ownerId = await factory.IdOfAsync("founder");
        deputyId = await factory.IdOfAsync("deputy");
        var memberId = await factory.IdOfAsync("member");
        var project = await owner.CreateProjectAsync("RANA");
        await owner.AddMemberAsync(project.Id, deputyId);
        await owner.AddMemberAsync(project.Id, memberId);

        takeOver.Armed = true;
        var response = await owner.PutAsJsonAsync($"{Projects}/{project.Id}/owner", new { userId = memberId });

        Assert.Equal((HttpStatusCode.Forbidden, "project_owner_required"), (response.StatusCode, await TestHttp.ProblemCodeAsync(response)));
        // 흉내 낸 앞선 넘기기는 같은 트랜잭션에서 실행했으므로 거절과 함께 되돌려진다. 넘기기가 일어나지 않았는지만 본다.
        Assert.NotEqual(memberId, await factory.QueryDbAsync(db => db.Projects.Single().OwnerId));
        Assert.False(await factory.QueryDbAsync(db => db.ProjectMembers.Single(m => m.UserId == ownerId).IsProjectAdmin));
        Assert.Empty(await factory.LogsAsync(AuditEvents.ProjectOwnerChanged));
    }

    /// <summary>삭제된 소유자의 프로젝트는 관리자가 소유권을 넘겨 준다. 삭제된 소유자는 아무것도 할 수 없다.</summary>
    [Fact]
    public async Task An_admin_hands_over_the_project_of_a_deleted_owner()
    {
        var (owner, _, projectId) = await ProjectWithMemberAsync();
        var admin = await _factory.SignedInAsync("boss", isAdmin: true);
        var ownerId = await _factory.IdOfAsync("founder");
        var memberId = await _factory.IdOfAsync("member");
        (await admin.DeleteAsync($"/api/v1/admin/users/{ownerId}")).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"{Projects}/{projectId}/owner", new { userId = memberId })).StatusCode);

        var previous = Assert.Single(await admin.MembersAsync(projectId), m => m.User.Id == ownerId);
        Assert.True(previous.User.IsDeleted);
    }

    // ── 휴지통 정리 ──

    [Fact]
    public async Task The_cleanup_purges_projects_whose_trash_retention_ended()
    {
        using var factory = new RanaApiFactory(new Dictionary<string, string> { ["Rana:Trash:RetentionDays"] = "3" });
        var owner = await factory.SignedInAsync("founder");
        var old = await owner.CreateProjectAsync("OLD");
        var recent = await owner.CreateProjectAsync("RECENT");
        await owner.CreateProjectAsync("LIVE");
        (await owner.DeleteAsync($"{Projects}/{old.Id}")).EnsureSuccessStatusCode();
        (await owner.DeleteAsync($"{Projects}/{recent.Id}")).EnsureSuccessStatusCode();
        await factory.WithDbAsync(db => db.Projects.Single(p => p.Id == old.Id).DeletedAt = DateTime.UtcNow.AddDays(-4));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<ProjectService>().PurgeExpiredAsync(CancellationToken.None));
        }

        Assert.Equal(["LIVE", "RECENT"], await factory.QueryDbAsync(db => db.Projects.OrderBy(p => p.Key).Select(p => p.Key).ToList()));
        var purged = Assert.Single(await factory.LogsAsync(AuditEvents.ProjectPurged));
        Assert.Equal((old.Id, AuditActorKind.System, AuditVia.Server, "retention"), (purged.TargetId, purged.ActorKind, purged.Via, DetailsOf(purged).GetProperty("cause").GetString()));
    }

    /// <summary>
    /// 정리 작업이 기간이 지난 목록을 읽은 뒤, 누가 그 프로젝트를 복원했다가 다시 휴지통에 넣었으면 보관 기간이 새로 시작된 것이라 지우지 않는다.
    /// 목록을 읽은 뒤 지우는 트랜잭션이 시작될 때 휴지통에 넣은 시각을 지금으로 바꿔 그 순서를 만든다.
    /// </summary>
    [Fact]
    public async Task The_cleanup_keeps_a_project_put_back_into_the_trash_after_it_listed_it()
    {
        var retrash = new RunOnTransactionStartInterceptor(
            "UPDATE projects SET deleted_at = $p0 WHERE key = 'OLD'",
            () => DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", System.Globalization.CultureInfo.InvariantCulture));
        using var factory = new RanaApiFactory(new Dictionary<string, string> { ["Rana:Trash:RetentionDays"] = "3" }, With(retrash));
        var owner = await factory.SignedInAsync("founder");
        var old = await owner.CreateProjectAsync("OLD");
        (await owner.DeleteAsync($"{Projects}/{old.Id}")).EnsureSuccessStatusCode();
        await factory.WithDbAsync(db => db.Projects.Single(p => p.Id == old.Id).DeletedAt = DateTime.UtcNow.AddDays(-4));

        retrash.Armed = true;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<ProjectService>().PurgeExpiredAsync(CancellationToken.None));
        }

        Assert.False(retrash.Armed);
        Assert.Equal(["OLD"], await factory.QueryDbAsync(db => db.Projects.Select(p => p.Key).ToList()));
        Assert.Empty(await factory.LogsAsync(AuditEvents.ProjectPurged));
    }

    [Fact]
    public async Task Trash_retention_has_a_floor_of_one_day()
    {
        using var factory = new RanaApiFactory(new Dictionary<string, string> { ["Rana:Trash:RetentionDays"] = "0" });
        await using var scope = factory.Services.CreateAsyncScope();

        Assert.Equal(TimeSpan.FromDays(1), scope.ServiceProvider.GetRequiredService<ProjectService>().TrashRetention);
    }

    // ── 사용자 찾기 ──

    [Fact]
    public async Task Anyone_signed_in_finds_living_people_by_username_or_name_without_emails()
    {
        var searcher = await _factory.SignedInAsync("searcher", roleIds: []);
        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "searcher").Name = "찾는 사람");
        await _factory.CreateUserAsync("alice", PermissionTestKit.Password);
        await _factory.CreateUserAsync("bob", PermissionTestKit.Password);
        await _factory.CreateUserAsync("gone", PermissionTestKit.Password);
        await _factory.WithDbAsync(db =>
        {
            db.Users.Single(u => u.NormalizedUsername == "bob").Name = "Alicia Bob";
            db.Users.Single(u => u.NormalizedUsername == "bob").Email = "zzz@example.com";
            db.Users.Single(u => u.NormalizedUsername == "bob").NormalizedEmail = "zzz@example.com";
            db.Users.Single(u => u.NormalizedUsername == "gone").DeletedAt = DateTime.UtcNow;
        });

        var found = (await searcher.GetFromJsonAsync<UserSearchResponse>("/api/v1/users?search=ALI", TestHttp.Json))!.Users;
        Assert.Equal(["alice", "bob"], found.Select(u => u.Username));
        Assert.Empty((await searcher.GetFromJsonAsync<UserSearchResponse>("/api/v1/users?search=zzz", TestHttp.Json))!.Users);
        Assert.Empty((await searcher.GetFromJsonAsync<UserSearchResponse>("/api/v1/users?search=gone", TestHttp.Json))!.Users);
        Assert.Equal(["searcher"], (await searcher.GetFromJsonAsync<UserSearchResponse>("/api/v1/users?search=찾는", TestHttp.Json))!.Users.Select(u => u.Username));
        Assert.DoesNotContain("email", await searcher.GetStringAsync("/api/v1/users?search=bob"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_request"), await searcher.GetAsync("/api/v1/users?limit=21").OutcomeAsync());
        Assert.Equal(2, (await searcher.GetFromJsonAsync<UserSearchResponse>("/api/v1/users?limit=2", TestHttp.Json))!.Users.Count);
    }
}
