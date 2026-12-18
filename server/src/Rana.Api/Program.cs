using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Rana.Api;
using Rana.Api.Auth;
using Rana.Api.Commands;
using Rana.Api.Features.Admin;
using Rana.Api.Features.Audit;
using Rana.Api.Features.Auth;
using Rana.Api.Features.MemberTags;
using Rana.Api.Features.Permissions;
using Rana.Api.Features.Profiles;
using Rana.Api.Features.ProjectMembers;
using Rana.Api.Features.ProjectRoles;
using Rana.Api.Features.Projects;
using Rana.Api.Features.Roles;
using Rana.Api.Features.Sessions;
using Rana.Api.Features.Tags;
using Rana.Api.Features.Tasks;
using Rana.Api.Features.TaskStatuses;
using Rana.Api.Features.Users;
using Rana.Api.Json;
using Rana.Api.Localization;
using Rana.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi(options => options.AddSchemaTransformer<OptionalSchemaTransformer>());
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = ApiProblems.AddMissingCode);
builder.Services.AddHttpContextAccessor();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
    // null이 올 수 없는 값에 null이 오거나 필수 값이 빠진 요청은 역직렬화 단계에서 거절한다 (서비스까지 가서 500이 나지 않게).
    options.SerializerOptions.RespectNullableAnnotations = true;
    options.SerializerOptions.RespectRequiredConstructorParameters = true;
});
// 바인딩 실패를 예외로 올려 BadRequestExceptionHandler가 invalid_request로 답하게 한다.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.AddExceptionHandler<BadRequestExceptionHandler>();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddRanaData(builder.Configuration);
builder.Services.AddRanaAuth(builder.Configuration, builder.Environment);
builder.Services.AddRanaLocalization(builder.Configuration);

builder.Services.AddSingleton<PasswordHashGate>();
builder.Services.AddScoped<AuditWriter>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<ProfileService>();
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<UserAdminService>();
builder.Services.AddScoped<RoleService>();
builder.Services.AddScoped<PermissionService>();
builder.Services.AddScoped<UserDirectoryService>();
builder.Services.AddScoped<ProjectService>();
builder.Services.AddScoped<ProjectMemberService>();
builder.Services.AddScoped<ProjectRoleService>();
builder.Services.AddScoped<MemberTagService>();
builder.Services.AddSingleton<TrashPolicy>();
builder.Services.AddScoped<TaskAccess>();
builder.Services.AddScoped<TaskHistoryWriter>();
builder.Services.AddScoped<TaskAssignments>();
builder.Services.AddScoped<TaskStatusService>();
builder.Services.AddScoped<TagService>();
builder.Services.AddScoped<TaskService>();
builder.Services.AddScoped<TaskTrashService>();
builder.Services.AddScoped<TaskHistoryService>();
builder.Services.AddHostedService<SessionCleanupService>();
builder.Services.AddHostedService<AuditRetentionService>();
builder.Services.AddHostedService<TrashCleanupService>();

var app = builder.Build();
app.WarnIfDataDirectoryIsShared();

var isCreateAdmin = CreateAdminCommand.IsInvoked(args, out var adminUsername);
if (isCreateAdmin && adminUsername is null)
{
    return await CreateAdminCommand.PrintUsageAsync(app.Services);
}

// TODO(3단계): 업그레이드 전 자동 백업을 붙인다 (기획 문서의 버전 관리).
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<RanaDbContext>().Database.MigrateAsync();
}

// create-admin으로 만드는 첫 관리자도 기본 역할을 받도록, 다른 일보다 먼저 심는다.
await RoleSeeder.SeedDefaultRoleAsync(app.Services, CancellationToken.None);

if (isCreateAdmin)
{
    return await CreateAdminCommand.RunAsync(app.Services, adminUsername!);
}

app.UseExceptionHandler();
app.UseProblemBodiesForApi();
app.UseNoStoreForApi();
app.UseAuthentication();
// 로그인한 사용자의 Locale을 알아야 하므로 인증 다음에 언어를 정한다.
app.UseRequestLocale();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    // /openapi/v1.json. 웹과 MCP 서버의 API 클라이언트를 여기서 생성한다.
    app.MapOpenApi();
}

// 클라이언트가 연결할 때 호환 여부를 판단하는 엔드포인트. 버전이 바뀌어도 경로는 고정한다.
app.MapGet("/api/info", () => ServerInfo.Current)
    .WithName("GetServerInfo");

var v1 = app.MapGroup("/api/v1");
v1.MapAuthEndpoints();
v1.MapMeEndpoints();
v1.MapSessionEndpoints();
v1.MapAdminUserEndpoints();
v1.MapAuditEndpoints();
v1.MapRoleEndpoints();
v1.MapPermissionEndpoints();
v1.MapUserEndpoints();
v1.MapProjectEndpoints();
v1.MapProjectMemberEndpoints();
v1.MapProjectRoleEndpoints();
v1.MapMemberTagEndpoints();
v1.MapTaskStatusEndpoints();
v1.MapTagEndpoints();
v1.MapTaskEndpoints();
foreach (var extension in app.Services.GetServices<IApiEndpointExtension>())
{
    extension.Map(v1);
}

await app.RunAsync();
return 0;

/// <summary>WebApplicationFactory&lt;Program&gt;으로 테스트하려고 공개한다.</summary>
public partial class Program;
