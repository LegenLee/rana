import { execFileSync } from 'node:child_process';
import path from 'node:path';

import { expect, type APIRequestContext, type Page } from '@playwright/test';

import { apiPort, en, repoRoot, serverEnv } from './env';

const serverDll = path.join(repoRoot, 'server', 'src', 'Rana.Api', 'bin', 'Debug', 'net10.0', 'Rana.Api.dll');

/** 서버 명령 create-admin으로 관리자를 만들고 일회용 비밀번호를 돌려준다. 실제 설치의 첫 단계와 같다. */
export function createAdmin(username: string): string {
  const output = execFileSync('dotnet', [serverDll, 'create-admin', username], {
    env: { ...process.env, ...serverEnv },
    encoding: 'utf8',
  });
  const [before, after] = en.server.createAdmin.oneTimePassword.split('{password}');
  const line = output.split('\n').find((l) => l.startsWith(before ?? '') && l.trimEnd().endsWith(after ?? ''));
  const password = line?.slice(before?.length ?? 0, line.trimEnd().length - (after?.length ?? 0));
  if (!password) {
    throw new Error(`create-admin printed no one-time password:\n${output}`);
  }
  return password;
}

/** 일회용 비밀번호를 API로 바꾸어, 바로 로그인할 수 있는 사용자를 만든다. */
export async function createUserWithPassword(request: APIRequestContext, username: string, password: string) {
  const oneTimePassword = createAdmin(username);
  const api = `http://localhost:${apiPort}/api/v1`;
  expect((await request.post(`${api}/auth/login`, { data: { username, password: oneTimePassword } })).ok()).toBe(true);
  const { token } = (await (await request.get(`${api}/auth/csrf`)).json()) as { token: string };
  const changed = await request.post(`${api}/auth/change-password`, {
    data: { currentPassword: oneTimePassword, newPassword: password },
    headers: { 'X-CSRF-TOKEN': token },
  });
  expect(changed.status()).toBe(204);
}

export async function signIn(page: Page, username: string, password: string) {
  await page.locator('input[name="username"]').fill(username);
  await page.locator('input[name="password"]').fill(password);
  await page.getByRole('button', { name: en.login.submit }).click();
}
