using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Rana.Data;

public static class DbErrors
{
    /// <summary>유니크 인덱스나 기본 키 위반인가. 길이 초과 같은 다른 저장 실패와 가르기 위해 제공자별 오류 코드를 본다.</summary>
    public static bool IsUniqueViolation(DbUpdateException exception) => exception.InnerException switch
    {
        // SQLITE_CONSTRAINT_UNIQUE(2067), SQLITE_CONSTRAINT_PRIMARYKEY(1555)
        SqliteException { SqliteExtendedErrorCode: 2067 or 1555 } => true,
        PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } => true,
        _ => false,
    };
}
