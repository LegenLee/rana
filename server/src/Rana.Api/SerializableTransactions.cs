using System.Data;
using Microsoft.EntityFrameworkCore;
using Rana.Data;

namespace Rana.Api;

/// <summary>읽은 것을 보고 판단해 쓰는 일을 다른 요청과 겹치지 않게 돌린다.</summary>
public static class SerializableTransactions
{
    private const int MaxAttempts = 3;

    /// <summary>
    /// Serializable 트랜잭션으로 돌린다. 오류를 돌려주면 되돌리고(추적 중인 변경도 버린다), 성공하면 확정한다.
    /// PostgreSQL의 READ COMMITTED에서는 읽고 판단한 사이에 다른 요청이 바꾼 것을 놓칠 수 있다
    /// (예: 두 관리자가 서로를 동시에 내리면 각 문장이 상대를 아직 관리자로 보아 둘 다 성공한다).
    /// Serializable은 그중 하나를 직렬화 실패로 되돌리므로, 처음부터 다시 해 본다 (그때는 바뀐 것을 본다).
    /// work는 다시 불려도 되게 만든다: 엔터티는 work 안에서 새로 읽거나 만든다.
    /// </summary>
    public static async Task<ServiceResult<T>> SerializableAsync<T>(this RanaDbContext db, Func<Task<ServiceResult<T>>> work, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            try
            {
                var result = await work();
                if (result.Error is null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
                else
                {
                    // 되돌린 변경이 추적 엔터티에 남아, 같은 요청에서 나중에 저장하는 코드가 생겨도 함께 저장되지 않게 한다.
                    db.ChangeTracker.Clear();
                }

                return result;
            }
            catch (Exception exception) when (attempt < MaxAttempts && DbErrors.IsSerializationFailure(exception))
            {
                // 실패한 시도에서 바꾼 엔터티가 다음 시도에 섞이지 않게 비운다.
                db.ChangeTracker.Clear();
            }
        }
    }
}
