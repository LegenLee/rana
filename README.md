# 라나 (Rana)

A task management app built for collaborating with LLM agents.

LLM 에이전트(Claude Code, Codex)와 함께 일하는 설치형 업무 관리 프로그램입니다. 작업이 바뀌면 열려 있는 LLM 세션에 알림이 가고, LLM은 MCP 도구로 작업을 조회하고 고칩니다.

지금은 1단계(MVP)의 뼈대만 있습니다. 기획은 [docs/rana.md](docs/rana.md), 0단계 PoC 결과는 [poc/README.md](poc/README.md)에 있습니다.

## 구성

| 경로 | 내용 |
|---|---|
| `server/` | ASP.NET Core 서버 (.NET 10). `Rana.Api`, `Rana.Core`, `Rana.Data`, 제공자별 EF Core 마이그레이션(`Rana.Data.Migrations.Sqlite`, `Rana.Data.Migrations.Postgres`) |
| `web/` | 웹 클라이언트 (Vue 3, TypeScript, [@rio-m3e/vue](https://github.com/LegenLee/rio)) |
| `mcp/` | LLM이 라나와 이야기하는 로컬 MCP 서버 (TypeScript) |
| `packages/ui/` | 웹, 데스크톱, 앱이 함께 쓰는 Vue 컴포넌트와 화면 문자열 |
| `packages/api-client/` | 서버 API 클라이언트 |
| `poc/` | 0단계 PoC (Claude Code Channels, `codex queue`) |

데스크톱(Electron), 앱(Capacitor), 푸시 중계 서버는 2, 3단계에서 더합니다.

## 준비물

- Node.js 24 이상 (26 권장)
- pnpm 11 (`corepack enable`로 `package.json`의 버전을 씁니다)
- .NET 10 SDK

## 실행

```bash
pnpm install

pnpm dev:server   # http://localhost:5080 (GET /api/info, 개발 모드에서 /openapi/v1.json)
pnpm dev:web      # Vite 개발 서버. /api 요청은 5080으로 넘깁니다
```

MCP 서버는 LLM 도구가 stdio로 띄웁니다. 직접 띄워 보려면 `pnpm --filter @rana/mcp start`를 쓰고, 서버 주소는 `RANA_SERVER_URL`(기본값 `http://localhost:5080`)로 바꿉니다.

## 검사

```bash
pnpm typecheck     # TypeScript 패키지 전체
pnpm build         # 웹 빌드
pnpm test:server   # 서버 테스트
```

## 라이선스

[MIT](LICENSE)
