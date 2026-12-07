using System.Text;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Rana.Data;

/// <summary>
/// 열거형을 snake_case 문자열로 저장한다 (예: InProgress → in_progress).
/// 숫자보다 사람이 읽기 쉽고, 다른 언어로 백엔드를 바꿔도 그대로 읽힌다.
/// </summary>
public sealed class SnakeCaseEnumConverter<TEnum>() : ValueConverter<TEnum, string>(
    value => EnumNames.ToSnakeCase(value.ToString()),
    text => Enum.Parse<TEnum>(text.Replace("_", string.Empty), true))
    where TEnum : struct, Enum;

/// <summary>
/// DateTime은 UTC로 저장하고, 읽을 때 Kind를 Utc로 붙인다.
/// SQLite는 Kind를 기억하지 못하고, PostgreSQL(timestamptz)은 Utc만 받기 때문이다.
/// </summary>
public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    value => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime(),
    value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

public static class EnumNames
{
    public static string ToSnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c) && i > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }
}
