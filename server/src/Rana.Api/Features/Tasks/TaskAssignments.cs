using Microsoft.EntityFrameworkCore;
using Rana.Core.Projects;
using Rana.Data;

namespace Rana.Api.Features.Tasks;

/// <summary>구성원이 빠질 때 맡은 작업을 비운다 (ProjectMemberService.RemoveAsync).</summary>
public sealed class TaskAssignments(RanaDbContext db, TaskHistoryWriter history, TimeProvider time)
{
    /// <summary>
    /// 그 사람이 맡은 작업을 모두 미할당으로 바꾼다. 완료된 것과 휴지통의 것도 포함한다 (담당자는 구성원이어야 한다).
    /// 작업마다 이력을 더하기만 하고, 저장은 부르는 쪽이 한다. 부르는 쪽의 트랜잭션 안에서, 프로젝트를 잠근 뒤에만 쓴다
    /// (그러지 않으면 읽은 뒤에 맡겨진 작업을 놓친다).
    /// </summary>
    public async Task UnassignAllAsync(Guid projectId, Guid userId, string cause, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("UnassignAllAsync must run inside an explicit transaction.");
        }

        var taskIds = await db.Tasks.Where(t => t.ProjectId == projectId && t.AssigneeId == userId).Select(t => t.Id).ToListAsync(cancellationToken);
        if (taskIds.Count == 0)
        {
            return;
        }

        var now = time.GetUtcNow().UtcDateTime;
        await db.Tasks
            .Where(t => t.ProjectId == projectId && t.AssigneeId == userId)
            .ExecuteUpdateAsync(
                s => s.SetProperty(t => t.AssigneeId, (Guid?)null).SetProperty(t => t.Version, t => t.Version + 1).SetProperty(t => t.UpdatedAt, now),
                cancellationToken);
        foreach (var taskId in taskIds)
        {
            history.Add(taskId, TaskHistoryFields.Assignee, userId.ToString(), null, now, cause);
        }
    }
}
