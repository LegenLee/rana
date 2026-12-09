using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rana.Api.Auth;
using Rana.Core.Entities;
using Rana.Data;

namespace Rana.Api.Features.Audit;

/// <summary>누가 했나</summary>
public readonly record struct AuditActor(AuditActorKind Kind, Guid? Id = null)
{
    public static AuditActor Person(Guid id) => new(AuditActorKind.User, id);
    public static readonly AuditActor ServerCommand = new(AuditActorKind.ServerCommand);
    public static readonly AuditActor System = new(AuditActorKind.System);
    public static readonly AuditActor Anonymous = new(AuditActorKind.Anonymous);
}

/// <summary>남길 사건 하나. Details는 허용한 필드만 담은 객체로 만든다 (엔터티를 그대로 넣지 않는다).</summary>
public sealed record AuditEntry(
    string Event,
    string? TargetType = null,
    Guid? TargetId = null,
    object? Details = null,
    Guid? ProjectId = null,
    AuditActor? Actor = null,
    Guid? SessionId = null,
    AuditVia? Via = null);

/// <summary>
/// 감사 기록을 쓴다. 누가, 어디서, 어느 세션에서, IP와 브라우저 정보는 지금 HTTP 요청에서 채운다.
/// 서버 명령이나 서버가 스스로 하는 일은 RunAs로 행위자와 경로를 정한다.
/// <list type="bullet">
/// <item>Add: 바꾸는 일과 같은 SaveChanges에서 저장되도록 더하기만 한다.</item>
/// <item>WriteAsync: 바로 저장한다. ExecuteUpdate만 하는 경로에서, 바꾸는 문장들과 같은 트랜잭션 안에서 부른다.</item>
/// <item>CountAsync: 집계 행의 횟수를 올린다 (무제한으로 올 수 있는 시도).</item>
/// </list>
/// WriteAsync의 취소 토큰은 부르는 쪽이 정한다: 보안 기록(로그인 실패, 잠김, 도난 판정)은 요청이 끊겨도 남아야 하므로
/// CancellationToken.None을 넘긴다 (.claude/rules/01_database.md). CountAsync가 모으는 시도도 보안 기록이라 늘 취소를 받지 않는다.
/// </summary>
public sealed class AuditWriter(RanaDbContext db, IHttpContextAccessor httpContextAccessor, CurrentUser currentUser, TimeProvider time)
{
    public const int UserAgentMaxLength = 512;

    // 2026-12-09 역할 설명의 전과 후를 함께 남기도록 상한을 8192에서 16384로 올림.
    /// <summary>
    /// details JSON의 최대 길이. 기본 인코더는 한글과 이모지를 UTF-16 단위마다 6자(\uXXXX)로 적으므로, 길이가 묶인 필드의 전과 후를 담는
    /// 가장 큰 기록(설명 1024자의 전과 후가 든 role.updated, 약 13K자)도 들어가게 잡는다.
    /// </summary>
    public const int DetailsMaxLength = 16384;

    private static readonly JsonSerializerOptions DetailsJson = new(JsonSerializerDefaults.Web);

    private AuditActor? _actor;
    private AuditVia? _via;

    /// <summary>HTTP 요청이 아닌 곳(서버 명령, 정리 작업, 시작할 때의 심기)에서 이 범위의 행위자와 경로를 정한다.</summary>
    public void RunAs(AuditActor actor, AuditVia via)
    {
        _actor = actor;
        _via = via;
    }

    public void Add(AuditEntry entry) => db.AuditLogs.Add(Build(entry, time.GetUtcNow().UtcDateTime));

    public async Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        Add(entry);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// (사건, 1시간 구간, IP, 대상)마다 행 하나의 횟수를 올린다. 키에는 NULL이 들어가지 않게 빈 값으로 채운다
    /// (유니크 인덱스는 NULL끼리를 서로 다른 값으로 보아, 그대로면 시도마다 새 행이 생긴다).
    /// </summary>
    public async Task CountAsync(string @event, string? targetType = null, Guid? targetId = null)
    {
        // 유니크 위반 뒤 다시 올리는 방식은 문장마다 바로 확정되는 것을 전제로 한다. PostgreSQL은 트랜잭션 안의 유니크 위반이
        // 그 트랜잭션 전체를 중단시켜(25P02) 다시 하는 UPDATE도 실패한다. SQLite 테스트로는 잡히지 않으니 여기서 막는다.
        if (db.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException("CountAsync must not run inside an explicit transaction.");
        }

        var now = time.GetUtcNow().UtcDateTime;
        var window = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        var ip = IpAddress();
        var key = $"{@event}|{window:yyyyMMddHH}|{ip ?? ""}|{targetId?.ToString("N") ?? ""}";
        DateTime? lastOccurredAt = now;

        // 다른 요청이 같은 행을 먼저 만들면 유니크 위반이 나니, 한 번 더 올려 본다.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var bumped = await db.AuditLogs
                .Where(a => a.AggregateKey == key)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Count, a => a.Count + 1)
                    .SetProperty(a => a.LastOccurredAt, lastOccurredAt), CancellationToken.None);
            if (bumped > 0)
            {
                return;
            }

            var row = Build(new AuditEntry(@event, targetType, targetId, Actor: AuditActor.Anonymous), window);
            row.AggregateKey = key;
            row.LastOccurredAt = now;
            db.AuditLogs.Add(row);
            try
            {
                await db.SaveChangesAsync(CancellationToken.None);
                return;
            }
            catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
            {
                db.Entry(row).State = EntityState.Detached;
            }
        }
    }

    private AuditLog Build(AuditEntry entry, DateTime occurredAt)
    {
        if (!AuditEvents.All.ContainsKey(entry.Event))
        {
            throw new InvalidOperationException($"Unknown audit event '{entry.Event}'. Add it to AuditEvents.");
        }

        var actor = entry.Actor ?? _actor ?? (currentUser.Id is { } id ? AuditActor.Person(id) : AuditActor.Anonymous);
        return new AuditLog
        {
            OccurredAt = occurredAt,
            Event = entry.Event,
            ActorKind = actor.Kind,
            ActorId = actor.Id,
            Via = entry.Via ?? _via ?? RequestVia(),
            SessionId = entry.SessionId ?? (_actor is null ? currentUser.SessionId : null),
            TargetType = entry.TargetType,
            TargetId = entry.TargetId,
            ProjectId = entry.ProjectId,
            Details = Serialize(entry.Details),
            IpAddress = IpAddress(),
            UserAgent = UserAgent(),
        };
    }

    /// <summary>요청이 온 경로. 쿠키는 웹, Bearer는 그 세션을 만든 클라이언트(데스크톱, 앱)다.</summary>
    private AuditVia? RequestVia() => currentUser.Client switch
    {
        ClientKind.Web => AuditVia.Web,
        ClientKind.Desktop => AuditVia.Desktop,
        ClientKind.App => AuditVia.App,
        _ => null,
    };

    private string? IpAddress() => FormatIp(httpContextAccessor.HttpContext?.Connection.RemoteIpAddress);

    /// <summary>IPv6에 담긴 IPv4(::ffff:1.2.3.4)는 IPv4로 적는다. 같은 클라이언트가 두 표현으로 나뉘어 집계되지 않게.</summary>
    public static string? FormatIp(System.Net.IPAddress? address) =>
        address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4().ToString() : address?.ToString();

    private string? UserAgent() => httpContextAccessor.HttpContext?.Request.Headers.UserAgent.ToString() switch
    {
        null or "" => null,
        { Length: > UserAgentMaxLength } agent => agent[..UserAgentMaxLength],
        var agent => agent,
    };

    private static string? Serialize(object? details)
    {
        if (details is null)
        {
            return null;
        }

        var json = JsonSerializer.Serialize(details, DetailsJson);
        // 허용한 필드만 담으므로 넘을 일이 없다. 넘으면 무엇을 담는지 다시 봐야 하는 코드 실수다.
        return json.Length <= DetailsMaxLength
            ? json
            : throw new InvalidOperationException($"Audit details are {json.Length} characters, more than {DetailsMaxLength}.");
    }
}
