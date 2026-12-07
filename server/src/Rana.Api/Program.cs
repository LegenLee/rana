using Rana.Api;
using Rana.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddRanaData(builder.Configuration);

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    // /openapi/v1.json. 웹과 MCP 서버의 API 클라이언트를 여기서 생성한다.
    app.MapOpenApi();
}

// 클라이언트가 연결할 때 호환 여부를 판단하는 엔드포인트. 버전이 바뀌어도 경로는 고정한다.
app.MapGet("/api/info", () => ServerInfo.Current)
    .WithName("GetServerInfo");

// 기능 API는 /api/v1 아래에 둔다.

app.Run();

// WebApplicationFactory<Program>으로 테스트하려고 공개한다.
public partial class Program;
