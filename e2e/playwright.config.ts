import { mkdirSync, rmSync } from 'node:fs';

import { defineConfig, devices } from '@playwright/test';

import { apiPort, runDirectory, serverEnv, webPort } from './support/env';

// 실행마다 빈 DB로 시작한다. 워커도 이 파일을 다시 읽으므로 처음 읽는 메인 프로세스에서만 비운다.
if (!process.env['TEST_WORKER_INDEX']) {
  rmSync(runDirectory, { recursive: true, force: true });
  mkdirSync(runDirectory, { recursive: true });
}

export default defineConfig({
  testDir: 'tests',
  // 한 서버와 SQLite 하나를 함께 쓴다. 테스트마다 사용자를 따로 만들지만, 순서대로 돌려 흔들림을 줄인다.
  workers: 1,
  forbidOnly: !!process.env['CI'],
  reporter: [['list']],
  use: {
    baseURL: `http://localhost:${webPort}`,
    locale: 'en-US',
    trace: 'retain-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: [
    {
      command: 'dotnet run --project ../server/src/Rana.Api --no-launch-profile',
      url: `http://localhost:${apiPort}/api/info`,
      env: serverEnv,
      // 개발 중에 띄워 둔 서버를 잘못 쓰지 않게, 늘 새로 띄운다.
      reuseExistingServer: false,
      timeout: 180_000,
    },
    {
      command: `pnpm --dir ../web exec vite --port ${webPort} --strictPort`,
      url: `http://localhost:${webPort}`,
      env: { RANA_API_URL: `http://localhost:${apiPort}` },
      reuseExistingServer: false,
      timeout: 60_000,
    },
  ],
});
