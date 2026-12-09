using Rana.Core.Permissions;
using static Rana.Core.Permissions.ProjectAccess;

namespace Rana.Api.Tests;

/// <summary>
/// 프로젝트 동작 판단 (ProjectPermissions.Judge). DB를 모르는 순수 함수라 메모리 데이터로 본다.
/// DB를 거치는 판단은 ProjectPermissionDbTests에 있다.
/// </summary>
public sealed class ProjectPermissionTests
{
    private static readonly ProjectAction Action = ProjectActions.TaskCreate;

    private static readonly Guid Owner = Guid.CreateVersion7();
    private static readonly Guid Someone = Guid.CreateVersion7();
    private static readonly PermissionProject Project = new(Guid.CreateVersion7(), Owner, InTrash: false);
    private static readonly PermissionProject Trashed = Project with { InTrash = true };

    private static PermissionUser User(Guid? id = null, bool isAdmin = false, bool isDeleted = false) => new(id ?? Someone, isAdmin, isDeleted);

    private static PermissionMember Member(bool isProjectAdmin = false, params ProjectRoleGrant[] roles) => new(isProjectAdmin, roles);

    private static ProjectRoleGrant Grant(Guid projectId, params ProjectAction[] actions) => new(projectId, [.. actions.Select(a => a.Key)]);

    [Fact]
    public void A_member_has_only_the_actions_of_their_roles_in_that_project()
    {
        var member = Member(roles: [Grant(Project.Id, ProjectActions.TaskCreate, ProjectActions.CommentCreate)]);

        Assert.Equal(Allowed, ProjectPermissions.Judge(User(), Project, member, ProjectActions.TaskCreate));
        Assert.Equal(Allowed, ProjectPermissions.Judge(User(), Project, member, ProjectActions.CommentCreate));
        Assert.Equal(Denied, ProjectPermissions.Judge(User(), Project, member, ProjectActions.TaskDelete));
    }

    [Fact]
    public void Roles_of_another_project_are_ignored_even_if_the_data_points_at_them()
    {
        var member = Member(roles: [Grant(Guid.CreateVersion7(), Action)]);

        Assert.Equal(Denied, ProjectPermissions.Judge(User(), Project, member, Action));
    }

    [Fact]
    public void Several_roles_add_up()
    {
        var member = Member(roles: [Grant(Project.Id, ProjectActions.TaskCreate), Grant(Project.Id, ProjectActions.TagCreate)]);

        Assert.Equal(Allowed, ProjectPermissions.Judge(User(), Project, member, ProjectActions.TaskCreate));
        Assert.Equal(Allowed, ProjectPermissions.Judge(User(), Project, member, ProjectActions.TagCreate));
    }

    [Fact]
    public void A_project_admin_has_every_action_of_that_project()
    {
        Assert.All(ProjectActions.All, action => Assert.Equal(Allowed, ProjectPermissions.Judge(User(), Project, Member(isProjectAdmin: true), action)));
    }

    [Fact]
    public void Turning_off_project_admin_brings_back_the_role_limits()
    {
        Assert.Equal(Denied, ProjectPermissions.Judge(User(), Project, Member(isProjectAdmin: false), Action));
    }

    [Fact]
    public void The_owner_is_a_project_admin_without_a_member_row()
    {
        Assert.All(ProjectActions.All, action => Assert.Equal(Allowed, ProjectPermissions.Judge(User(Owner), Project, member: null, action)));
    }

    [Fact]
    public void An_admin_has_every_action_without_being_a_member()
    {
        Assert.All(ProjectActions.All, action => Assert.Equal(Allowed, ProjectPermissions.Judge(User(isAdmin: true), Project, member: null, action)));
    }

    [Fact]
    public void Someone_outside_the_project_does_not_learn_it_exists()
    {
        Assert.Equal(None, ProjectPermissions.Judge(User(), Project, member: null, Action));
        Assert.Equal(None, ProjectPermissions.Judge(User(), project: null, member: null, Action));
    }

    [Fact]
    public void In_the_trash_nobody_acts_and_only_those_who_can_restore_see_it()
    {
        Assert.Equal(Denied, ProjectPermissions.Judge(User(isAdmin: true), Trashed, null, Action));
        Assert.Equal(Denied, ProjectPermissions.Judge(User(Owner), Trashed, null, Action));
        Assert.Equal(Denied, ProjectPermissions.Judge(User(), Trashed, Member(isProjectAdmin: true), Action));
        Assert.Equal(None, ProjectPermissions.Judge(User(), Trashed, Member(roles: [Grant(Project.Id, Action)]), Action));
        Assert.Equal(None, ProjectPermissions.Judge(User(), Trashed, null, Action));
    }

    [Fact]
    public void A_deleted_user_has_nothing_even_as_the_owner()
    {
        Assert.Equal(None, ProjectPermissions.Judge(User(Owner, isDeleted: true), Project, Member(isProjectAdmin: true), Action));
        Assert.Equal(None, ProjectPermissions.Judge(User(isAdmin: true, isDeleted: true), Project, null, Action));
    }
}
