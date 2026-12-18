using Rana.Core.Projects;

namespace Rana.Api.Tests;

/// <summary>분수 인덱스 문자열과 작업 번호. DB 없이 시험한다.</summary>
public sealed class SortKeysTests
{
    private static void AssertBetween(string? before, string key, string? after)
    {
        Assert.True(before is null || string.CompareOrdinal(before, key) < 0, $"{key} must come after {before}");
        Assert.True(after is null || string.CompareOrdinal(key, after) < 0, $"{key} must come before {after}");
    }

    [Theory]
    [InlineData(null, null, "a0")]
    [InlineData("a0", null, "a1")]
    [InlineData("az", null, "b00")]
    [InlineData("bzz", null, "c000")]
    [InlineData("Zz", null, "a0")]
    [InlineData(null, "a0", "Zz")]
    [InlineData(null, "Z0", "Yzz")]
    [InlineData(null, "a0V", "a0")]
    [InlineData("a0", "a1", "a0V")]
    [InlineData("a0", "a2", "a1")]
    [InlineData("a0", "a0V", "a0G")]
    [InlineData("a0", "a01", "a00V")]
    [InlineData("a1V", "a25", "a2")]
    [InlineData("a01", "a025", "a02")]
    public void Between_gives_a_short_key_in_the_gap(string? before, string? after, string expected)
    {
        Assert.Equal(expected, SortKeys.Between(before, after));
        AssertBetween(before, expected, after);
    }

    [Theory]
    [InlineData("a1", "a0")]
    [InlineData("a0", "a0")]
    [InlineData("a00", null)] // 소수부는 0으로 끝나지 않는다.
    [InlineData("b0", null)] // b의 정수부는 3자다.
    [InlineData("0", null)]
    [InlineData("", null)]
    [InlineData("a가", null)]
    public void Keys_that_are_malformed_or_out_of_order_are_refused(string before, string? after) =>
        Assert.Throws<ArgumentException>(() => SortKeys.Between(before, after));

    /// <summary>아무 자리에나 수천 번 끼워 넣어도 순서가 지켜지고 겹치지 않는다. 난수의 씨앗을 고정해 늘 같은 순서로 돈다.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Random_inserts_keep_a_strict_order(int seed)
    {
        var random = new Random(seed);
        var keys = new List<string>();
        for (var i = 0; i < 3000; i++)
        {
            var index = random.Next(keys.Count + 1);
            keys.Insert(index, SortKeys.Between(index == 0 ? null : keys[index - 1], index == keys.Count ? null : keys[index]));
        }

        for (var i = 1; i < keys.Count; i++)
        {
            AssertBetween(keys[i - 1], keys[i], null);
        }

        Assert.All(keys, key => Assert.InRange(key.Length, 2, SortKeys.MaxLength));
    }

    [Fact]
    public void Adding_at_either_end_keeps_keys_short()
    {
        string first = "a0", last = "a0";
        for (var i = 0; i < 5000; i++)
        {
            var (before, after) = (SortKeys.Between(null, first), SortKeys.Between(last, null));
            AssertBetween(null, before, first);
            AssertBetween(last, after, null);
            (first, last) = (before, after);
        }

        Assert.InRange(first.Length, 2, 4);
        Assert.InRange(last.Length, 2, 4);
    }

    [Theory]
    [InlineData(null, null, 100)]
    [InlineData("a5", null, 100)]
    [InlineData(null, "a5", 100)]
    [InlineData("a0", "a1", 100)]
    [InlineData("a0", "a1", 0)]
    public void Many_gives_that_many_keys_in_order(string? before, string? after, int count)
    {
        var keys = SortKeys.Many(before, after, count);

        Assert.Equal(count, keys.Count);
        for (var i = 0; i < count; i++)
        {
            AssertBetween(i == 0 ? before : keys[i - 1], keys[i], i == count - 1 ? after : null);
        }

        Assert.All(keys, key => Assert.InRange(key.Length, 2, 5));
    }

    [Theory]
    [InlineData("RANA-123", "RANA", 123)]
    [InlineData("rana-1", "RANA", 1)]
    public void Task_numbers_are_read_whatever_the_case(string text, string key, int number)
    {
        Assert.Equal((key, number), TaskNumber.Parse(text));
        Assert.Equal(text.ToUpperInvariant(), TaskNumber.Format(key, number));
    }

    [Theory]
    [InlineData("RANA")]
    [InlineData("RANA-")]
    [InlineData("RANA-0")]
    [InlineData("RANA--1")]
    [InlineData("RANA-1-2")]
    [InlineData("RANA- 1")]
    [InlineData("RANA-99999999999")]
    [InlineData("-1")]
    [InlineData("라나-1")]
    [InlineData("")]
    public void Anything_else_is_not_a_task_number(string text) => Assert.Null(TaskNumber.Parse(text));
}
