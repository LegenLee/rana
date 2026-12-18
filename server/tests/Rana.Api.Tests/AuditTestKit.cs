using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rana.Core.Entities;

namespace Rana.Api.Tests;

/// <summary>
/// 그 사건의 감사 기록을 저장하려 하면 실패시킨다. 기록이 실패하면 바꾸는 일도 되돌려지는지 보려는 것이다.
/// Armed를 끄면 통과시킨다 (서버가 켜질 때 심는 기본 역할처럼 준비 단계에서도 남는 사건을 시험할 때).
/// </summary>
public sealed class FailAuditInterceptor(string @event) : SaveChangesInterceptor
{
    public bool Armed { get; set; } = true;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Armed && eventData.Context!.ChangeTracker.Entries<AuditLog>().Any(e => e.State == EntityState.Added && e.Entity.Event == @event))
        {
            throw new DbUpdateException($"Injected failure while saving the audit record '{@event}'.");
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}

/// <summary>
/// 그 종류의 엔터티를 새로 저장하려 하면 실패시킨다. 함께 저장해야 하는 것 가운데 일부만 남지 않는지 보려는 것이다.
/// Armed를 끄면 통과시킨다 (준비 단계에서는 저장되고, 시험할 때만 실패하게).
/// </summary>
public sealed class FailAddingInterceptor<TEntity> : SaveChangesInterceptor
    where TEntity : class
{
    public bool Armed { get; set; } = true;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Armed && eventData.Context!.ChangeTracker.Entries<TEntity>().Any(e => e.State == EntityState.Added))
        {
            throw new DbUpdateException($"Injected failure while saving a new {typeof(TEntity).Name}.");
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}

/// <summary>
/// 명령 텍스트가 조건에 맞는 SQL을 실행하려 하면 실패시킨다. ExecuteUpdate처럼 SaveChanges를 거치지 않는 문장이
/// 여럿 이어지다 중간에 실패해도 앞의 문장이 되돌려지는지 보려는 것이다.
/// </summary>
public sealed class FailOnCommandInterceptor(Func<string, bool> matches) : DbCommandInterceptor
{
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    private void Check(DbCommand command)
    {
        if (matches(command.CommandText))
        {
            throw new InvalidOperationException("Injected failure while running a matching SQL command.");
        }
    }
}

/// <summary>그 사건을 처음 저장할 때 한 번만 PostgreSQL의 직렬화 실패(40001)를 흉내 낸다. SQLite는 이 실패가 나지 않으므로 재시도 경로를 지나게 하려는 것이다.</summary>
public sealed class SerializationFailureOnceInterceptor(string @event) : SaveChangesInterceptor
{
    private int _thrown;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context!.ChangeTracker.Entries<AuditLog>().Any(e => e.State == EntityState.Added && e.Entity.Event == @event)
            && Interlocked.Exchange(ref _thrown, 1) == 0)
        {
            throw new DbUpdateException("Injected serialization failure.", new PostgresException("could not serialize access", "ERROR", "ERROR", "40001"));
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}

/// <summary>
/// 명령 텍스트가 조건에 맞는 SQL이 실행되면 토큰을 취소한다. 요청이 도중에 끊긴 것처럼 만들어,
/// 보안 사건의 기록이 취소를 받지 않고 끝까지 남는지 보려는 것이다.
/// </summary>
public sealed class CancelOnCommandInterceptor(Func<string, bool> matches, CancellationTokenSource source) : DbCommandInterceptor
{
    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
    }

    private void Check(DbCommand command)
    {
        if (matches(command.CommandText))
        {
            source.Cancel();
        }
    }
}

/// <summary>그 사건의 감사 기록을 저장하기 직전에 멈춰 세운다. Release를 부를 때까지 기다린다.</summary>
public sealed class HoldAuditInterceptor(string @event) : SaveChangesInterceptor
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context!.ChangeTracker.Entries<AuditLog>().Any(e => e.State == EntityState.Added && e.Entity.Event == @event))
        {
            Entered.TrySetResult();
            await Release.Task;
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}

internal static class AuditTestKit
{
    public static Action<IServiceCollection> With(IInterceptor interceptor) =>
        services => services.AddSingleton(interceptor);

    /// <summary>명령 텍스트에 이 SQL이 있는가. 이름을 감싸는 따옴표는 보지 않는다 (SQLite에는 붙고 PostgreSQL에는 붙지 않는다).</summary>
    public static Func<string, bool> Sql(string text) => command => command.Replace("\"", "", StringComparison.Ordinal).Contains(text, StringComparison.Ordinal);

    public static Task<List<AuditLog>> LogsAsync(this RanaApiFactory factory, string? @event = null) =>
        factory.QueryDbAsync(db => db.AuditLogs
            .Where(a => @event == null || a.Event == @event)
            .OrderBy(a => a.OccurredAt).ThenBy(a => a.Id)
            .ToList());

    public static JsonElement DetailsOf(AuditLog log) => JsonDocument.Parse(log.Details!).RootElement;
}
