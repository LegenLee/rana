using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Features.Permissions;
using Rana.Api.Localization;
using Rana.Core.Permissions;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>동작 목록: 키와 스코프가 고정되어 있고, 화면 이름이 있고, 로그인한 누구나 목록을 읽는다.</summary>
public sealed partial class PermissionCatalogTests : IDisposable
{
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [GeneratedRegex(@"^[a-z]+(_[a-z]+)*\.[a-z]+(_[a-z]+)*$")]
    private static partial Regex KeyFormat();

    [Fact]
    public void Keys_are_unique_and_each_has_one_scope()
    {
        var keys = ActionCatalog.All.Select(a => a.Key).ToList();

        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(SystemActions.All.Count + ProjectActions.All.Count, keys.Count);
    }

    /// <summary>스코프마다 찾기는 제 스코프의 키만 안다. 역할에 적힌 다른 스코프의 키가 권한을 주지 않게.</summary>
    [Fact]
    public void Each_scope_finds_only_its_own_keys()
    {
        Assert.All(SystemActions.All, a => Assert.Same(a, SystemActions.Find(a.Key)));
        Assert.All(ProjectActions.All, a => Assert.Same(a, ProjectActions.Find(a.Key)));
        Assert.All(SystemActions.All, a => Assert.Null(ProjectActions.Find(a.Key)));
        Assert.All(ProjectActions.All, a => Assert.Null(SystemActions.Find(a.Key)));
        Assert.Null(SystemActions.Find("no.such_action"));
        Assert.Null(ProjectActions.Find(null));
    }

    [Fact]
    public void Keys_are_area_dot_verb_in_snake_case()
    {
        Assert.All(ActionCatalog.All, a => Assert.Matches(KeyFormat(), a.Key));
    }

    /// <summary>
    /// 키의 뜻과 스코프는 바꾸지 않는다 (옛 역할에 남은 키가 새 권한을 주지 않게). 이 표가 바뀌면 일부러 바꾼 것인지 다시 본다.
    /// </summary>
    [Fact]
    public void The_key_to_scope_table_is_pinned()
    {
        (string, ActionScope)[] expected =
        [
            ("project.create", ActionScope.System),
            ("chat.create_group", ActionScope.System),
            ("project.update", ActionScope.Project),
            ("status.manage", ActionScope.Project),
            ("task.create", ActionScope.Project),
            ("task.update", ActionScope.Project),
            ("task.change_status", ActionScope.Project),
            ("task.delete", ActionScope.Project),
            ("comment.create", ActionScope.Project),
            ("tag.create", ActionScope.Project),
            ("member_tag.create", ActionScope.Project),
            ("member_tag.assign", ActionScope.Project),
        ];

        Assert.Equal(expected, ActionCatalog.All);
    }

    [Fact]
    public void Every_action_has_a_name_on_screen()
    {
        var catalog = _factory.Services.GetRequiredService<MessageCatalog>();

        Assert.All(ActionCatalog.All.Select(a => a.Key), key =>
        {
            Assert.NotEqual($"actions.{key}", catalog.Get("ko", $"actions.{key}"));
            Assert.NotEqual($"actions.{key}", catalog.Get("en", $"actions.{key}"));
        });
    }

    [Fact]
    public async Task Anyone_signed_in_reads_the_list_in_their_language()
    {
        var member = await _factory.SignedInAsync("member", roleIds: []);
        member.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");

        var list = (await member.GetFromJsonAsync<ActionListResponse>("/api/v1/permissions/actions", TestHttp.Json))!;

        Assert.Equal(ActionCatalog.All, list.Actions.Select(a => (a.Key, a.Scope)));
        Assert.Equal("Create projects", list.Actions[0].Name);
    }

    [Fact]
    public async Task The_list_needs_a_signed_in_user()
    {
        var response = await _factory.CreateClient().GetAsync("/api/v1/permissions/actions");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("  Dev  ", RoleNameValidation.Valid)]
    [InlineData("   ", RoleNameValidation.Empty)]
    [InlineData(null, RoleNameValidation.Empty)]
    public void Role_names_are_trimmed_before_checking(string? name, RoleNameValidation expected)
    {
        Assert.Equal(expected, RoleName.Validate(name));
    }

    [Fact]
    public void Role_names_count_64_characters_after_trimming()
    {
        Assert.Equal(RoleNameValidation.Valid, RoleName.Validate(" " + new string('a', 64) + " "));
        Assert.Equal(RoleNameValidation.TooLong, RoleName.Validate(new string('a', 65)));
    }

    [Fact]
    public void Role_names_compare_after_nfc_and_lowercasing()
    {
        Assert.Equal(RoleName.Normalize("개발".Normalize(System.Text.NormalizationForm.FormC)), RoleName.Normalize("개발".Normalize(System.Text.NormalizationForm.FormD)));
        Assert.Equal("dev", RoleName.Normalize(" DEV "));
    }
}
