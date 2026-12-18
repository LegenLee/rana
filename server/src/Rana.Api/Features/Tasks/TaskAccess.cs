using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Core.Permissions;
using Rana.Data;

namespace Rana.Api.Features.Tasks;

/// <summary>
/// 보이는 작업 하나와, 그 프로젝트에서 요청한 사용자가 할 수 있는 일. TaskAccess.GateAsync가 만든다.
/// 휴지통에 있는 작업은 복원과 영구 삭제만 된다 (409 task_in_trash).
/// </summary>
public sealed record TaskGate(Guid TaskId, Guid ProjectId, bool InTrash, ProjectGate Project)
{
    public ServiceError? CanDo(ProjectAction action) => InTrash ? ServiceError.Conflict("task_in_trash") : Project.CanDo(action);

    /// <summary>휴지통에 있는 작업을 복원하거나 영구 삭제한다. 프로젝트를 관리하는 사람만 된다.</summary>
    public ServiceError? CanManageTrash() =>
        !Project.Manages ? ServiceError.Forbidden("project_admin_required")
        : !InTrash ? ServiceError.Conflict("task_not_in_trash")
        : null;
}

/// <summary>작업의 id나 번호로 그 작업을 볼 수 있는지 판단한다.</summary>
public sealed class TaskAccess(RanaDbContext db, PermissionService permissions)
{
    /// <summary>
    /// 볼 수 없는 작업은 모두 404 task_not_found다: 없는 작업, 구성원이 아닌 프로젝트의 작업, 휴지통에 있는데 프로젝트를 관리하지 않는 경우.
    /// 작업이 있다는 것도 드러내지 않는다. 프로젝트가 휴지통에 있으면 관리하는 사람에게만 409 project_in_trash다.
    /// </summary>
    public async Task<ServiceResult<TaskGate>> GateAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var task = await db.Tasks.AsNoTracking()
            .Where(t => t.Id == taskId)
            .Select(t => new { t.ProjectId, InTrash = t.DeletedAt != null })
            .SingleOrDefaultAsync(cancellationToken);
        if (task is null)
        {
            return ServiceError.NotFound("task_not_found");
        }

        var project = await permissions.ProjectAsync(task.ProjectId, cancellationToken);
        if (project.CanSee() is not null || (task.InTrash && !project.Manages))
        {
            return ServiceError.NotFound("task_not_found");
        }

        return project.CanRead() is { } inTrash ? inTrash : new TaskGate(taskId, task.ProjectId, task.InTrash, project);
    }
}
