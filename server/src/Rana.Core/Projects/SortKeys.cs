namespace Rana.Core.Projects;

/// <summary>
/// 분수 인덱스 문자열. 두 키 사이에 늘 새 키를 만들 수 있어, 하나를 옮길 때 다른 행을 고치지 않는다 (칸반 열과 열 안의 작업 순서).
/// 키는 정수부와 소수부로 이루어진다. 정수부의 첫 글자가 길이를 정하고(a는 2자, b는 3자. 앞쪽으로는 Z가 2자, Y가 3자),
/// 소수부는 0으로 끝나지 않는다. 끝에 더할 때는 정수부가 하나씩 늘어 짧게 유지된다 (a0, a1, …, az, b00).
/// 크고 작음은 바이트 순이다. DB의 정렬 규칙도 바이트 순이어야 한다 (RanaDbContext의 sort_key).
/// </summary>
public static class SortKeys
{
    /// <summary>키의 최대 길이 (칼럼 길이와 같다). 같은 자리에 계속 끼워 넣으면 키가 길어진다. 넘으면 그 목록의 키를 새로 매긴다.</summary>
    public const int MaxLength = 64;

    private const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private const char Zero = '0';

    /// <summary>가장 작은 정수부. 이보다 앞의 정수부는 없다.</summary>
    private static readonly string SmallestInteger = "A" + new string(Zero, 26);

    /// <summary>before와 after 사이의 키. before가 null이면 맨 앞, after가 null이면 맨 뒤, 둘 다 null이면 첫 키다.</summary>
    /// <exception cref="ArgumentException">키의 꼴이 아니거나 before가 after보다 앞이 아니다.</exception>
    public static string Between(string? before, string? after)
    {
        Check(before);
        Check(after);
        if (before is not null && after is not null && string.CompareOrdinal(before, after) >= 0)
        {
            throw new ArgumentException($"Sort key '{before}' must come before '{after}'.");
        }

        if (before is null)
        {
            if (after is null)
            {
                return "a0";
            }

            var first = IntegerPart(after);
            if (first == SmallestInteger)
            {
                return first + Midpoint("", after[first.Length..]);
            }

            // 소수부가 있으면 정수부만으로도 앞선다.
            return first.Length < after.Length ? first : Decrement(first);
        }

        var integer = IntegerPart(before);
        var fraction = before[integer.Length..];
        if (after is null)
        {
            return Increment(integer) ?? integer + Midpoint(fraction, null);
        }

        var afterInteger = IntegerPart(after);
        if (integer == afterInteger)
        {
            return integer + Midpoint(fraction, after[afterInteger.Length..]);
        }

        return Increment(integer) is { } next && string.CompareOrdinal(next, after) < 0 ? next : integer + Midpoint(fraction, null);
    }

    /// <summary>before와 after 사이의 키 count개. 앞에서부터 순서대로다.</summary>
    public static IReadOnlyList<string> Many(string? before, string? after, int count)
    {
        var keys = new string[count];
        if (after is null)
        {
            for (var i = 0; i < count; i++)
            {
                keys[i] = Between(i == 0 ? before : keys[i - 1], null);
            }
        }
        else
        {
            Fill(keys, 0, count, before, after);
        }

        return keys;
    }

    /// <summary>가운데부터 채워, 한쪽에서만 끼워 넣을 때처럼 키가 길어지지 않게 한다.</summary>
    private static void Fill(string[] keys, int start, int end, string? before, string after)
    {
        if (start >= end)
        {
            return;
        }

        var middle = start + ((end - start) / 2);
        keys[middle] = Between(before, after);
        Fill(keys, start, middle, before, keys[middle]);
        Fill(keys, middle + 1, end, keys[middle], after);
    }

    private static void Check(string? key)
    {
        if (key is null)
        {
            return;
        }

        if (key.Length == 0 || key.Any(c => !Digits.Contains(c)) || char.IsAsciiDigit(key[0]) || key == SmallestInteger
            || IntegerLength(key[0]) > key.Length || (key.Length > IntegerLength(key[0]) && key[^1] == Zero))
        {
            throw new ArgumentException($"Invalid sort key '{key}'.");
        }
    }

    private static int IntegerLength(char head) => head >= 'a' ? head - 'a' + 2 : 'Z' - head + 2;

    private static string IntegerPart(string key) => key[..IntegerLength(key[0])];

    /// <summary>소수부 둘의 사이. after가 null이면 끝이 없다. 빈 문자열은 0이다.</summary>
    private static string Midpoint(string before, string? after)
    {
        if (after is not null)
        {
            // 같은 앞부분은 그대로 두고 갈라지는 자리부터 따진다. before가 먼저 끝나면 0이 이어진다고 본다.
            var common = 0;
            while (common < after.Length && (common < before.Length ? before[common] : Zero) == after[common])
            {
                common++;
            }

            if (common > 0)
            {
                return after[..common] + Midpoint(common < before.Length ? before[common..] : "", after[common..]);
            }
        }

        var low = before.Length > 0 ? Digits.IndexOf(before[0]) : 0;
        var high = after is null ? Digits.Length : Digits.IndexOf(after[0]);
        if (high - low > 1)
        {
            return Digits[(low + high + 1) / 2].ToString();
        }

        // 이웃한 숫자다. after가 더 길면 그 첫 숫자만으로 앞서고, 아니면 before의 숫자를 두고 한 자리 더 내려간다.
        return after is { Length: > 1 } ? after[..1] : Digits[low] + Midpoint(before.Length > 0 ? before[1..] : "", null);
    }

    /// <summary>다음 정수부. 더 없으면 null이다.</summary>
    private static string? Increment(string integer)
    {
        var digits = integer.ToCharArray(1, integer.Length - 1);
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var next = Digits.IndexOf(digits[i]) + 1;
            if (next < Digits.Length)
            {
                digits[i] = Digits[next];
                return integer[0] + new string(digits);
            }

            digits[i] = Zero;
        }

        return integer[0] switch
        {
            'Z' => "a0",
            'z' => null,
            var head => (char)(head + 1) + new string(Zero, IntegerLength((char)(head + 1)) - 1),
        };
    }

    /// <summary>앞 정수부. SmallestInteger에는 부르지 않는다.</summary>
    private static string Decrement(string integer)
    {
        var digits = integer.ToCharArray(1, integer.Length - 1);
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var previous = Digits.IndexOf(digits[i]) - 1;
            if (previous >= 0)
            {
                digits[i] = Digits[previous];
                return integer[0] + new string(digits);
            }

            digits[i] = Digits[^1];
        }

        return integer[0] == 'a'
            ? "Z" + Digits[^1]
            : (char)(integer[0] - 1) + new string(Digits[^1], IntegerLength((char)(integer[0] - 1)) - 1);
    }
}
