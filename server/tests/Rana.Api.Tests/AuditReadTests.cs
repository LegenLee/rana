using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Features.Audit;
using Rana.Core.Entities;
using static Rana.Api.Tests.AuditTestKit;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>감사 기록 읽기 API와 보관 기간 정리.</summary>
public sealed class AuditReadTests : IDisposable
{
    private const string Password = "correct horse battery";
    private const string Logs = "/api/v1/admin/audit-logs";
    private readonly RanaApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<HttpClient> AdminAsync()
    {
        await _factory.CreateUserAsync("boss", Password, isAdmin: true);
        var client = _factory.CreateClient();
        await LoginAsync(client, "boss", Password);
        await UseCsrfAsync(client);
        return client;
    }

    private async Task<List<AuditLogResponse>> ReadAsync(HttpClient client, string query = "")
    {
        var response = await client.GetAsync($"{Logs}{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.Content.ReadFromJsonAsync<AuditLogListResponse>(TestHttp.Json))!.Logs];
    }

    private Task AddAsync(string @event, DateTime occurredAt, Guid? targetId = null) => _factory.WithDbAsync(db => db.AuditLogs.Add(new AuditLog
    {
        Event = @event,
        OccurredAt = occurredAt,
        ActorKind = AuditActorKind.System,
        TargetType = targetId is null ? null : AuditTargets.User,
        TargetId = targetId,
    }));

    // ── D. 읽기 ──

    [Fact]
    public async Task Only_admins_who_changed_their_password_can_read()
    {
        await _factory.CreateUserAsync("member", Password);
        var member = _factory.CreateClient();
        await LoginAsync(member, "member", Password);
        var fresh = await _factory.CreateUserAsync("fresh", password: null, isAdmin: true);
        var freshAdmin = _factory.CreateClient();
        await LoginAsync(freshAdmin, "fresh", fresh.OneTimePassword!);

        Assert.Equal("forbidden", await ProblemCodeAsync(await member.GetAsync(Logs)));
        Assert.Equal("unauthorized", await ProblemCodeAsync(await _factory.CreateClient().GetAsync(Logs)));
        Assert.Equal("password_change_required", await ProblemCodeAsync(await freshAdmin.GetAsync(Logs)));
    }

    [Fact]
    public async Task Newest_first_in_pages_cut_by_a_cursor()
    {
        var admin = await AdminAsync();
        var start = DateTime.UtcNow - TimeSpan.FromDays(1);
        for (var i = 0; i < 5; i++)
        {
            await AddAsync(AuditEvents.UserUnlocked, start + TimeSpan.FromMinutes(i));
        }

        var first = await ReadAsync(admin, $"?event={AuditEvents.UserUnlocked}&limit=2");
        var second = await ReadAsync(admin, $"?event={AuditEvents.UserUnlocked}&limit=2&before={first[^1].Id}");
        var last = await ReadAsync(admin, $"?event={AuditEvents.UserUnlocked}&limit=2&before={second[^1].Id}");

        var all = first.Concat(second).Concat(last).ToList();
        Assert.Equal(5, all.Select(l => l.Id).Distinct().Count());
        Assert.Equal(all.Select(l => l.OccurredAt).OrderDescending(), all.Select(l => l.OccurredAt));
        Assert.Single(last);
    }

    [Fact]
    public async Task The_cursor_keeps_order_among_records_of_the_same_moment()
    {
        var admin = await AdminAsync();
        var moment = DateTime.UtcNow - TimeSpan.FromHours(1);
        for (var i = 0; i < 4; i++)
        {
            await AddAsync(AuditEvents.UserUnlocked, moment);
        }

        var first = await ReadAsync(admin, $"?event={AuditEvents.UserUnlocked}&limit=2");
        var rest = await ReadAsync(admin, $"?event={AuditEvents.UserUnlocked}&limit=10&before={first[^1].Id}");

        Assert.Equal(4, first.Concat(rest).Select(l => l.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=201")]
    [InlineData("?before=0193e000-0000-7000-8000-000000000000")]
    [InlineData("?before=not-a-guid")]
    public async Task Bad_paging_is_a_bad_request(string query)
    {
        var admin = await AdminAsync();

        var response = await admin.GetAsync($"{Logs}{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_request", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task Filters_narrow_by_event_actor_target_and_a_half_open_time_range()
    {
        var admin = await AdminAsync();
        var target = Guid.CreateVersion7();
        var t = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        await AddAsync(AuditEvents.UserUnlocked, t, target);
        await AddAsync(AuditEvents.UserUnlocked, t + TimeSpan.FromHours(1), target);
        await AddAsync(AuditEvents.UserUnlocked, t + TimeSpan.FromHours(2), target);
        await AddAsync(AuditEvents.UserDeleted, t + TimeSpan.FromHours(1), target);

        var range = await ReadAsync(admin, $"?targetType=user&targetId={target}&event={AuditEvents.UserUnlocked}&from=2026-11-01T00:00:00Z&to=2026-11-01T02:00:00Z");

        Assert.Equal([t + TimeSpan.FromHours(1), t], range.Select(l => l.OccurredAt));
        var bossId = await _factory.QueryDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "boss").Id);
        await admin.PostAsJsonAsync("/api/v1/admin/users", new { username = "member", password = Password });
        var byBoss = await ReadAsync(admin, $"?actorId={bossId}");
        Assert.All(byBoss, l => Assert.Equal(bossId, l.ActorId));
        Assert.Contains(byBoss, l => l.Event == AuditEvents.UserCreated);
    }

    [Fact]
    public async Task Rows_name_the_actor_and_show_counts_of_aggregated_attempts()
    {
        var admin = await AdminAsync();
        await _factory.WithDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "boss").Name = "The Boss");
        await admin.PostAsJsonAsync("/api/v1/admin/users", new { username = "member", password = Password });
        for (var i = 0; i < 3; i++)
        {
            await LoginAsync(_factory.CreateClient(), "nobody", Password);
        }

        var created = Assert.Single(await ReadAsync(admin, $"?event={AuditEvents.UserCreated}&actorId={await _factory.QueryDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "boss").Id)}"));
        // 정각을 사이에 두면 1시간 구간이 둘로 나뉠 수 있어, 첫 행만 보되 횟수는 합으로 본다.
        var unknownRows = await ReadAsync(admin, $"?event={AuditEvents.LoginFailedUnknownUser}");
        var unknown = unknownRows[0];

        Assert.Equal(("boss", "The Boss", AuditActorKind.User, AuditVia.Web), (created.ActorUsername, created.ActorName, created.ActorKind, created.Via));
        Assert.Equal("member", created.Details!.Value.GetProperty("username").GetString());
        Assert.InRange(unknownRows.Count, 1, 2);
        Assert.Equal((3, AuditActorKind.Anonymous), (unknownRows.Sum(r => r.Count), unknown.ActorKind));
        Assert.NotNull(unknown.LastOccurredAt);
    }

    // ── E. 보관 ──

    private async Task<int> PurgeAsync(RanaApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AuditService>().PurgeAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Frequent_sign_in_records_go_after_90_days_and_the_rest_after_a_year()
    {
        var now = DateTime.UtcNow;
        await AddAsync(AuditEvents.LoginFailed, now - TimeSpan.FromDays(100));
        await AddAsync(AuditEvents.LoginFailed, now - TimeSpan.FromDays(10));
        await AddAsync(AuditEvents.UserDeleted, now - TimeSpan.FromDays(100));
        await AddAsync(AuditEvents.UserDeleted, now - TimeSpan.FromDays(400));
        // 잠김과 도난 판정은 드물고 사건 대응에 값져서 1년 갈래다.
        await AddAsync(AuditEvents.LockedOut, now - TimeSpan.FromDays(100));
        await AddAsync(AuditEvents.RefreshTokenReused, now - TimeSpan.FromDays(100));

        Assert.Equal(2, await PurgeAsync(_factory));

        // 서버가 켜질 때 심는 기본 역할의 role.created는 갓 남은 것이라 남는다. 비교에서 뺀다.
        var left = await _factory.LogsAsync();
        // 2026-12-15 순서와 상관없이 비교함. 같은 시각의 기록은 id(uuidv7) 순으로 읽히는데, 같은 밀리초에 만든 id는 뒷부분이 무작위라 순서가 바뀐다.
        (string, int)[] expected = [(AuditEvents.UserDeleted, 100), (AuditEvents.LockedOut, 100), (AuditEvents.RefreshTokenReused, 100), (AuditEvents.LoginFailed, 10)];
        Assert.Equal(
            expected.Order(),
            left.Where(l => l.Event is not (AuditEvents.AuditPurged or AuditEvents.RoleCreated)).Select(l => (l.Event, (int)Math.Round((now - l.OccurredAt).TotalDays))).Order());
        var purged = Assert.Single(await _factory.LogsAsync(AuditEvents.AuditPurged));
        Assert.Equal((AuditActorKind.System, AuditVia.Server, 2), (purged.ActorKind, purged.Via, DetailsOf(purged).GetProperty("deleted").GetInt32()));
    }

    [Fact]
    public async Task Retention_shorter_than_90_days_is_raised_to_90()
    {
        using var factory = new RanaApiFactory(new Dictionary<string, string>
        {
            ["Rana:Audit:ShortRetentionDays"] = "1",
            ["Rana:Audit:LongRetentionDays"] = "0",
        });
        var now = DateTime.UtcNow;
        await factory.WithDbAsync(db =>
        {
            db.AuditLogs.Add(new AuditLog { Event = AuditEvents.LoginFailed, OccurredAt = now - TimeSpan.FromDays(30) });
            db.AuditLogs.Add(new AuditLog { Event = AuditEvents.UserDeleted, OccurredAt = now - TimeSpan.FromDays(30) });
        });

        Assert.Equal(0, await PurgeAsync(factory));
        // 기본 역할을 심은 기록은 빼고 센다.
        Assert.Equal(2, (await factory.LogsAsync()).Count(l => l.Event != AuditEvents.RoleCreated));
    }

    [Fact]
    public async Task Nothing_to_purge_leaves_no_purge_record()
    {
        await AddAsync(AuditEvents.UserDeleted, DateTime.UtcNow);

        Assert.Equal(0, await PurgeAsync(_factory));
        Assert.Empty(await _factory.LogsAsync(AuditEvents.AuditPurged));
    }
}
