using Microsoft.EntityFrameworkCore;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Projects;
using Rana.Core.Entities;
using Rana.Core.Permissions;
using Rana.Core.Projects;
using Rana.Data;

namespace Rana.Api.Features.Tasks;

/// <summary>
/// 작업의 휴지통. 옮기기는 task.delete 동작이고, 복원과 영구 삭제는 프로젝트를 관리하는 사람만 한다. HTTP는 모른다.
/// 옮기기와 복원은 작업 이력에 남기고, 영구 삭제는 이력도 함께 지워지므로 감사 기록(task.purged)에 남긴다.
/// </summary>
public sealed class TaskTrashService(RanaDbContext db, TaskAccess access, TaskHistoryWriter history, AuditWriter audit, TrashPolicy policy, TimeProvider time)
{
    /// <summary>휴지통으로 옮긴다. 상태와 자리는 그대로 두어, 복원하면 제자리로 돌아온다.</summary>
    public async Task<ServiceError?> TrashAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var gate = await access.GateAsync(taskId, cancellationToken);
        return gate.Error ?? gate.Value!.CanDo(ProjectActions.TaskDelete) ?? await SetTrashedAsync(gate.Value!, trashed: true, cancellationToken);
    }

    public async Task<ServiceError?> RestoreAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var gate = await access.GateAsync(taskId, cancellationToken);
        return gate.Error ?? gate.Value!.CanManageTrash() ?? await SetTrashedAsync(gate.Value!, trashed: false, cancellationToken);
    }

    /// <summary>휴지통에 있는 작업을 바로 영구 삭제한다. 되돌릴 수 없다.</summary>
    public async Task<ServiceError?> PurgeAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var gate = await access.GateAsync(taskId, cancellationToken);
        return gate.Error ?? gate.Value!.CanManageTrash() ?? await PurgeOneAsync(gate.Value!.ProjectId, taskId, "purged", null, cancellationToken);
    }

    /// <summary>
    /// 보관 기간이 지난 작업을 영구 삭제한다 (TrashCleanupService). 서버가 스스로 한 일로 남긴다.
    /// 휴지통에 있는 프로젝트의 작업은 건드리지 않는다: 프로젝트와 함께 지워지거나, 프로젝트를 복원한 뒤의 정리 때 지워진다.
    /// 작업마다 따로 확정하므로, 중간에 실패해도 앞의 것은 지워진 채로 남고 나머지는 다음 정리 때 지운다.
    /// </summary>
    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken)
    {
        var before = time.GetUtcNow().UtcDateTime - policy.Retention;
        var expired = await db.Tasks
            .Where(t => t.DeletedAt != null && t.DeletedAt < before && db.Projects.Any(p => p.Id == t.ProjectId && p.DeletedAt == null))
            .Select(t => new { t.ProjectId, t.Id })
            .ToListAsync(cancellationToken);
        audit.RunAs(AuditActor.System, AuditVia.Server);
        var purged = 0;
        foreach (var task in expired)
        {
            // 그사이 복원되었거나, 복원했다가 다시 휴지통에 넣어 보관 기간이 새로 시작되었으면 넘어간다.
            if (await PurgeOneAsync(task.ProjectId, task.Id, "retention", before, cancellationToken) is null)
            {
                purged++;
            }
        }

        return purged;
    }

    private async Task<ServiceError?> SetTrashedAsync(TaskGate gate, bool trashed, CancellationToken cancellationToken)
    {
        var result = await db.WithProjectLockAsync<bool>(gate.ProjectId, async () =>
        {
            var now = time.GetUtcNow().UtcDateTime;
            DateTime? deletedAt = trashed ? now : null;
            var changed = await db.Tasks
                .Where(t => t.Id == gate.TaskId && (trashed ? t.DeletedAt == null : t.DeletedAt != null))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.DeletedAt, deletedAt).SetProperty(t => t.UpdatedAt, now), cancellationToken);
            if (changed == 0)
            {
                // 권한을 본 뒤 다른 요청이 먼저 옮겼거나 영구 삭제했다.
                return await db.Tasks.AnyAsync(t => t.Id == gate.TaskId, cancellationToken)
                    ? ServiceError.Conflict(trashed ? "task_in_trash" : "task_not_in_trash")
                    : ServiceError.NotFound("task_not_found");
            }

            history.Add(gate.TaskId, trashed ? TaskHistoryFields.Trashed : TaskHistoryFields.Restored, null, null, now);
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }

    /// <summary>
    /// 휴지통에 있는 것만 지운다. 태그, 댓글, 이력은 DB가 cascade로 지운다. 그사이 복원되었으면 409 task_not_in_trash다.
    /// trashedBefore를 주면(정리 작업) 그 시각 전에 휴지통에 들어간 것만 지운다 (ProjectService.PurgeOneAsync와 같은 까닭).
    /// </summary>
    private async Task<ServiceError?> PurgeOneAsync(Guid projectId, Guid taskId, string cause, DateTime? trashedBefore, CancellationToken cancellationToken)
    {
        var result = await db.WithProjectLockAsync<bool>(projectId, async () =>
        {
            var task = await db.Tasks
                .Where(t => t.Id == taskId)
                .Join(db.Projects, t => t.ProjectId, p => p.Id, (t, p) => new { p.Key, t.Number, t.Title })
                .SingleOrDefaultAsync(cancellationToken);
            if (task is null)
            {
                return ServiceError.NotFound("task_not_found");
            }

            var deleted = await db.Tasks
                .Where(t => t.Id == taskId && t.DeletedAt != null && (trashedBefore == null || t.DeletedAt < trashedBefore))
                .ExecuteDeleteAsync(cancellationToken);
            if (deleted == 0)
            {
                return ServiceError.Conflict("task_not_in_trash");
            }

            var details = new { key = task.Key, number = TaskNumber.Format(task.Key, task.Number), title = task.Title, cause };
            await audit.WriteAsync(new AuditEntry(AuditEvents.TaskPurged, AuditTargets.Task, taskId, details, ProjectId: projectId), cancellationToken);
            return true;
        }, cancellationToken);
        return result.Error;
    }
}
