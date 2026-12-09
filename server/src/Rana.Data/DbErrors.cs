using Microsoft.Data.Sqlite;
using Npgsql;

namespace Rana.Data;

public static class DbErrors
{
    /// <summary>
    /// 유니크 인덱스나 기본 키 위반인가. 길이 초과 같은 다른 저장 실패와 가르기 위해 제공자별 오류 코드를 본다.
    /// SaveChanges는 DbUpdateException으로 감싸 던지고 ExecuteUpdate와 SQL 문장은 제공자 예외를 그대로 던지므로, 안쪽 예외까지 따라간다.
    /// </summary>
    public static bool IsUniqueViolation(Exception exception) => Any(exception, inner => inner switch
    {
        // SQLite의 유니크 위반(SQLITE_CONSTRAINT_UNIQUE, 2067)과 기본 키 위반(SQLITE_CONSTRAINT_PRIMARYKEY, 1555)
        SqliteException { SqliteExtendedErrorCode: 2067 or 1555 } => true,
        PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } => true,
        _ => false,
    });

    /// <summary>가리키는 행이 없는 FK 위반인가. 확인한 뒤 대상이 먼저 지워진 경우를 다른 저장 실패와 가르려는 것이다.</summary>
    public static bool IsForeignKeyViolation(Exception exception) => Any(exception, inner => inner switch
    {
        // SQLite의 FK 위반(SQLITE_CONSTRAINT_FOREIGNKEY, 787)
        SqliteException { SqliteExtendedErrorCode: 787 } => true,
        PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } => true,
        _ => false,
    });

    /// <summary>
    /// Serializable 트랜잭션이 다른 트랜잭션과 겹쳐 되돌려졌는가 (PostgreSQL 40001). 처음부터 다시 하면 된다.
    /// EF가 감싸서 던지기도 하므로 안쪽 예외까지 따라간다. SQLite는 쓰기를 한 번에 하나씩 하므로 이 실패가 없다.
    /// </summary>
    public static bool IsSerializationFailure(Exception exception) =>
        Any(exception, inner => inner is PostgresException { SqlState: PostgresErrorCodes.SerializationFailure });

    private static bool Any(Exception exception, Func<Exception, bool> matches)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (matches(current))
            {
                return true;
            }
        }

        return false;
    }
}
