using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Rana.Data;

/// <summary>DB로 보내는 글자에 NUL(U+0000)이 있다. API는 400 invalid_request로 답한다 (BadRequestExceptionHandler).</summary>
public sealed class NulCharacterException() : Exception("A text value sent to the database contains a NUL character.");

/// <summary>
/// NUL이 든 문자열을 DB로 보내기 전에 거절한다. PostgreSQL의 text는 NUL을 담지 못해 22021로 실패하고(500),
/// SQLite는 담지만 문자열 함수가 거기서 끊겨 검색과 비교가 어긋난다. 어느 DB에서나 같은 답을 주려고 한곳에서 막는다.
/// 본문, 검색어, 경로 어디로 들어왔든 걸린다. JSON을 읽을 때 막지 않는 까닭: string의 변환기를 바꾸면 OpenAPI 문서에서 문자열의 타입이 사라진다.
/// </summary>
public sealed class NulCharacterInterceptor : DbCommandInterceptor
{
    public static readonly NulCharacterInterceptor Instance = new();

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return new(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return new(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return new(result);
    }

    private static void Check(DbCommand command)
    {
        foreach (DbParameter parameter in command.Parameters)
        {
            if (parameter.Value is string text && text.Contains('\0'))
            {
                throw new NulCharacterException();
            }
        }
    }
}
