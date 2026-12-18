using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Rana.Api.Auth;
using Rana.Api.Features.Roles;
using Rana.Core.Permissions;
using static Rana.Api.Tests.TestHttp;

namespace Rana.Api.Tests;

/// <summary>
/// 아직 쓰는 엔드포인트가 없는 권한 검사를 실제 인증, 필터, 정책 경로로 지나게 하려고 테스트 호스트에만 붙이는 엔드포인트.
/// <list type="bullet">
/// <item>GET /api/v1/test/actions/{키}: 시스템 동작마다 하나. 그 동작을 요구하고, 통과하면 204.</item>
/// <item>GET /api/v1/test/projects/{id}/{키}: 그 프로젝트에서 그 동작의 판단(allowed, denied, none).</item>
/// </list>
/// </summary>
public sealed class PermissionTestEndpoints : IApiEndpointExtension
{
    public static void Register(IServiceCollection services) => services.AddSingleton<IApiEndpointExtension, PermissionTestEndpoints>();

    public void Map(RouteGroupBuilder v1)
    {
        foreach (var action in SystemActions.All)
        {
            v1.MapGet($"/test/actions/{action.Key}", () => Results.NoContent())
                .RequireAuthorization()
                .RequirePasswordChanged()
                .RequireAction(action);
        }

        v1.MapGet("/test/projects/{projectId:guid}/{action}", async (Guid projectId, string action, PermissionService permissions, CancellationToken ct) =>
                ProjectActions.Find(action) is { } found
                    ? Results.Ok(new ProjectJudgement(await permissions.JudgeProjectAsync(projectId, found, ct)))
                    : Results.NotFound())
            .RequireAuthorization()
            .RequirePasswordChanged();
    }
}

public sealed record ProjectJudgement(ProjectAccess Access);

internal static class PermissionTestKit
{
    public const string Password = "correct horse battery";
    public const string Roles = "/api/v1/admin/roles";

    /// <summary>계정을 만들고 웹으로 로그인해 CSRF 토큰까지 실은 클라이언트. roleIds를 주지 않으면 기본 역할을 받는다.</summary>
    public static async Task<HttpClient> SignedInAsync(this RanaApiFactory factory, string username, bool isAdmin = false, IReadOnlyList<Guid>? roleIds = null)
    {
        await factory.CreateUserAsync(username, Password, isAdmin, roleIds: roleIds);
        var client = factory.CreateClient();
        (await LoginAsync(client, username, Password)).EnsureSuccessStatusCode();
        await UseCsrfAsync(client);
        return client;
    }

    public static Task<Guid> IdOfAsync(this RanaApiFactory factory, string username) =>
        factory.QueryDbAsync(db => db.Users.Single(u => u.NormalizedUsername == username).Id);

    public static Task<Guid> DefaultRoleIdAsync(this RanaApiFactory factory) =>
        factory.QueryDbAsync(db => db.SystemRoles.Single(r => r.IsDefault).Id);

    /// <summary>그 사용자에게 배정된 시스템 역할의 id (DB).</summary>
    public static Task<List<Guid>> RoleIdsOfAsync(this RanaApiFactory factory, Guid userId) =>
        factory.QueryDbAsync(db => db.UserRoles.Where(ur => ur.UserId == userId).Select(ur => ur.RoleId).ToList());

    public static async Task<RoleResponse> CreateRoleAsync(this HttpClient admin, string name, params string[] actions)
    {
        var response = await admin.PostAsJsonAsync(Roles, new { name, actions });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RoleResponse>())!;
    }

    public static async Task<RoleResponse> RoleAsync(this HttpClient admin, Guid roleId) =>
        (await admin.GetFromJsonAsync<RoleResponse>($"{Roles}/{roleId}"))!;

    public static Task<HttpResponseMessage> AssignAsync(this HttpClient admin, Guid userId, Guid roleId) =>
        admin.PostAsync($"/api/v1/admin/users/{userId}/roles/{roleId}", null);

    public static Task<HttpResponseMessage> UnassignAsync(this HttpClient admin, Guid userId, Guid roleId) =>
        admin.DeleteAsync($"/api/v1/admin/users/{userId}/roles/{roleId}");

    /// <summary>시스템 동작을 요구하는 시험 엔드포인트를 부른다 (PermissionTestEndpoints를 등록한 호스트에서).</summary>
    public static async Task<HttpStatusCode> TryActionAsync(this HttpClient client, string action) =>
        (await client.GetAsync($"/api/v1/test/actions/{action}")).StatusCode;

    public static async Task<ProjectAccess> JudgeAsync(this HttpClient client, Guid projectId, ProjectAction action) =>
        (await client.GetFromJsonAsync<ProjectJudgement>($"/api/v1/test/projects/{projectId}/{action.Key}", TestHttp.Json))!.Access;
}

/// <summary>
/// 명령 텍스트가 조건에 맞는 SQL이 실행된 직후, 같은 연결과 트랜잭션에서 SQL 하나를 더 실행한다 (Armed일 때 한 번만).
/// 두 문장 사이에 다른 요청이 끼어든 순서를 명시적으로 만들려는 것이다. SQL의 @p0에는 parameter가 돌려주는 값이 들어간다.
/// </summary>
public sealed class RunAfterCommandInterceptor(Func<string, bool> matches, string sql, Func<object> parameter) : DbCommandInterceptor
{
    public bool Armed { get; set; }

    public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (Armed && matches(command.CommandText))
        {
            Armed = false;
            await using var extra = command.Connection!.CreateCommand();
            extra.Transaction = command.Transaction;
            extra.CommandText = sql;
            var value = extra.CreateParameter();
            value.ParameterName = "p0";
            value.Value = parameter();
            extra.Parameters.Add(value);
            await extra.ExecuteNonQueryAsync(cancellationToken);
        }

        return result;
    }
}

/// <summary>명령 텍스트가 조건에 맞는 조회를 실행하기 직전에 Work를 한 번 끝까지 한다. 두 조회 사이에 다른 요청이 확정한 순서를 만들려는 것이다.</summary>
public sealed class RunBeforeQueryInterceptor(Func<string, bool> matches) : DbCommandInterceptor
{
    public Func<Task>? Work { get; set; }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (Work is { } work && matches(command.CommandText))
        {
            Work = null;
            await work();
        }

        return result;
    }
}

/// <summary>트랜잭션을 확정한 직후에 Work를 한 번 끝까지 한다. 확정한 뒤 응답을 만들기 전에 다른 요청이 끼어든 순서를 만들려는 것이다.</summary>
public sealed class RunAfterCommitInterceptor : DbTransactionInterceptor
{
    public Func<Task>? Work { get; set; }

    public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (Work is { } work)
        {
            Work = null;
            await work();
        }
    }
}

/// <summary>명령 텍스트가 조건에 맞는 조회가 트랜잭션 안에서 실행되었는지 Armed인 동안 적어 둔다.</summary>
public sealed class WatchQueriesInterceptor(Func<string, bool> matches) : DbCommandInterceptor
{
    public bool Armed { get; set; }

    public System.Collections.Concurrent.ConcurrentQueue<bool> InTransaction { get; } = new();

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (Armed && matches(command.CommandText))
        {
            InTransaction.Enqueue(command.Transaction is not null);
        }

        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}

/// <summary>
/// 트랜잭션이 시작된 직후, 같은 연결과 트랜잭션에서 SQL 하나를 더 실행한다 (Armed일 때 한 번만). SQL의 @p0에는 parameter가 돌려주는 값이 들어간다.
/// 트랜잭션 밖에서 읽고 판단한 뒤 트랜잭션에 들어가기 전에 다른 요청이 확정한 순서를 명시적으로 만들려는 것이다.
/// </summary>
public sealed class RunOnTransactionStartInterceptor(string sql, Func<object> parameter) : DbTransactionInterceptor
{
    public bool Armed { get; set; }

    public override async ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        if (Armed)
        {
            Armed = false;
            await using var extra = connection.CreateCommand();
            extra.Transaction = result;
            extra.CommandText = sql;
            var value = extra.CreateParameter();
            value.ParameterName = "p0";
            value.Value = parameter();
            extra.Parameters.Add(value);
            await extra.ExecuteNonQueryAsync(cancellationToken);
        }

        return result;
    }
}
