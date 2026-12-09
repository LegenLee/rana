using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Auth;
using Rana.Api.Features.Audit;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>비밀번호 해시의 동시 제한. CPU를 지키되, 그 때문에 정상 사용자가 잠기지는 않는다.</summary>
public sealed class PasswordHashGateTests
{
    private const string Password = "correct horse battery";

    private static PasswordHashGate Gate(int concurrency, int queue) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Rana:Auth:MaxConcurrentHashes"] = concurrency.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Rana:Auth:HashQueueLimit"] = queue.ToString(System.Globalization.CultureInfo.InvariantCulture),
        })
        .Build());

    [Fact]
    public async Task No_more_hashes_run_at_once_than_allowed()
    {
        var gate = Gate(concurrency: 2, queue: 10);
        var running = 0;
        var peak = 0;

        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var slot = await gate.EnterAsync(CancellationToken.None);
            Assert.NotNull(slot);
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, now);
            await Task.Delay(20);
            Interlocked.Decrement(ref running);
        }));

        Assert.Equal(2, peak);
    }

    [Fact]
    public async Task A_full_queue_is_refused_at_once()
    {
        var gate = Gate(concurrency: 1, queue: 1);
        using var held = await gate.EnterAsync(CancellationToken.None);
        var waiting = gate.EnterAsync(CancellationToken.None);

        Assert.Null(await gate.EnterAsync(CancellationToken.None));

        held!.Dispose();
        using var next = await waiting;
        Assert.NotNull(next);
    }

    [Fact]
    public async Task A_busy_server_answers_429_without_using_up_sign_in_attempts()
    {
        using var factory = new RanaApiFactory(new Dictionary<string, string>
        {
            ["Rana:Auth:MaxConcurrentHashes"] = "1",
            ["Rana:Auth:HashQueueLimit"] = "0",
        });
        await factory.CreateUserAsync("boss", Password, isAdmin: true);
        await factory.CreateUserAsync("member", Password);
        var admin = factory.CreateClient();
        await LoginAsync(admin, "boss", Password);
        await UseCsrfAsync(admin);
        var member = factory.CreateClient();
        await LoginAsync(member, "member", Password);
        await UseCsrfAsync(member);
        var gate = factory.Services.GetRequiredService<PasswordHashGate>();

        using (await gate.EnterAsync(CancellationToken.None))
        {
            var login = await LoginAsync(factory.CreateClient(), "member", Password);
            var change = await member.PostAsJsonAsync("/api/v1/auth/change-password", new { currentPassword = Password, newPassword = "another long password" });
            var create = await admin.PostAsJsonAsync("/api/v1/admin/users", new { username = "newcomer", password = Password });

            foreach (var response in new[] { login, change, create })
            {
                Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
                Assert.Equal("too_many_requests", await ProblemCodeAsync(response));
                Assert.Equal("1", response.Headers.GetValues("Retry-After").Single());
                Assert.DoesNotContain("errors.too_many_requests", await response.Content.ReadAsStringAsync());
            }
        }

        Assert.Equal(0, await factory.QueryDbAsync(db => db.Users.Single(u => u.NormalizedUsername == "member").FailedLoginCount));
        Assert.Empty(await factory.LogsAsync(AuditEvents.LoginFailed));
        Assert.Empty(await factory.LogsAsync(AuditEvents.PasswordChangeFailed));
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(factory.CreateClient(), "member", Password)).StatusCode);
    }

    [Fact]
    public async Task The_hash_slot_is_free_while_a_failure_is_still_being_written()
    {
        // 한 사람만 해시할 수 있고 기다릴 수 없는 서버. 실패 기록 쓰기가 멈춰 있는 동안에도 자리는 이미 비어 있어야 한다.
        var hold = new HoldAuditInterceptor(AuditEvents.LoginFailedUnknownUser);
        using var factory = new RanaApiFactory(
            new Dictionary<string, string> { ["Rana:Auth:MaxConcurrentHashes"] = "1", ["Rana:Auth:HashQueueLimit"] = "0" },
            AuditTestKit.With(hold));
        await factory.CreateUserAsync("member", Password);

        var slow = LoginAsync(factory.CreateClient(), "nobody", Password);
        await hold.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var fast = await LoginAsync(factory.CreateClient(), "member", Password);
        hold.Release.SetResult();

        Assert.Equal(HttpStatusCode.OK, fast.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await slow).StatusCode);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
