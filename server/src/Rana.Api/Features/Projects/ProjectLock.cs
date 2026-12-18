using Microsoft.EntityFrameworkCore;
using Rana.Data;

namespace Rana.Api.Features.Projects;

/// <summary>
/// 한 프로젝트 안의 작업, 상태, 태그, 구성원, 역할, 역할 배정을 바꾸는 일을 한 줄로 세운다. 트랜잭션의 첫 문장으로 프로젝트 행을 잠그므로,
/// 그 뒤에 읽는 것(마지막 작업 번호, 칸반 열의 이웃 키, 상태 목록, 구성원과 역할)은 커밋할 때까지 다른 요청이 바꾸지 못한다.
/// SerializableAsync를 쓰지 않는 까닭: 작업 만들기는 모두 같은 행(마지막 작업 번호)을 고치므로, LLM이 여럿을 한꺼번에 만들면
/// PostgreSQL에서 서로 직렬화 실패를 내고 재시도 횟수를 넘길 수 있다. 잠금은 실패하지 않고 기다린다.
/// 같은 까닭으로 이 잠금을 거치는 일에는 SerializableAsync를 섞지 않는다: Serializable은 첫 문장에서 스냅샷을 잡으므로,
/// 잠금을 기다리는 동안 앞선 쪽이 커밋하면 기다린 쪽이 직렬화 실패가 된다.
/// 위의 것을 바꾸는 모든 경로가 이 잠금을 거쳐야 뜻이 있다.
/// </summary>
public static class ProjectLock
{
    /// <summary>트랜잭션을 열고 프로젝트를 잠근 뒤 work를 돌린다. work가 오류를 돌려주면 되돌리고(추적 중인 변경도 버린다), 성공하면 확정한다.</summary>
    public static async Task<ServiceResult<T>> WithProjectLockAsync<T>(this RanaDbContext db, Guid projectId, Func<Task<ServiceResult<T>>> work, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await db.LockProjectAsync(projectId, cancellationToken) is { } problem ? problem : await work();
        if (result.Error is null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        else
        {
            db.ChangeTracker.Clear();
        }

        return result;
    }

    /// <summary>
    /// 휴지통 밖의 프로젝트 행을 잠근다. 값은 바꾸지 않는다. 부르는 쪽이 연 트랜잭션 안에서만 쓴다 (밖에서는 문장이 끝나면 바로 풀린다).
    /// 권한을 본 뒤 영구 삭제되었으면 404 project_not_found, 휴지통에 들어갔으면 409 project_in_trash다.
    /// </summary>
    public static async Task<ServiceError?> LockProjectAsync(this RanaDbContext db, Guid projectId, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("LockProjectAsync must run inside an explicit transaction.");
        }

        var locked = await db.Projects
            .Where(p => p.Id == projectId && p.DeletedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastTaskNumber, p => p.LastTaskNumber), cancellationToken);
        if (locked > 0)
        {
            return null;
        }

        return await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken)
            ? ServiceError.Conflict("project_in_trash")
            : ServiceError.NotFound("project_not_found");
    }
}
