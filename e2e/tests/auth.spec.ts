import { expect, test } from '@playwright/test';

import { en } from '../support/env';
import { createAdmin, createUserWithPassword, signIn } from '../support/server';

test('first sign-in with a one-time password goes through the password change', async ({ page }) => {
  const oneTimePassword = createAdmin('first');

  await page.goto('/settings');
  await expect(page).toHaveURL(/\/login\?redirect=/);
  await signIn(page, 'first', oneTimePassword);

  await expect(page).toHaveURL(/\/change-password/);
  await expect(page.getByText(en.password.required)).toBeVisible();
  await page.locator('input[name="current-password"]').fill(oneTimePassword);
  await page.locator('input[name="new-password"]').fill('first real password');
  await page.locator('input[name="confirm-password"]').fill('first real password');
  await page.getByRole('button', { name: en.password.submit }).click();

  await expect(page).toHaveURL(/\/settings$/);
  await expect(page.getByRole('heading', { name: en.settings.title })).toBeVisible();
  await expect(page.getByText(en.account.signedInAs.replace('{username}', 'first'))).toBeVisible();
});

test('signing out another browser from the device list ends its session', async ({ browser, request }) => {
  await createUserWithPassword(request, 'twobrowsers', 'correct horse battery');
  const here = await (await browser.newContext()).newPage();
  const there = await (await browser.newContext()).newPage();
  for (const page of [here, there]) {
    await page.goto('/login');
    await signIn(page, 'twobrowsers', 'correct horse battery');
    await expect(page).toHaveURL(/\/tasks$/);
  }

  await here.goto('/settings');
  const devices = here.locator('[data-device]');
  // createUserWithPassword가 API로 로그인한 세션 하나와 두 브라우저
  await expect(devices).toHaveCount(3);
  for (const other of await devices.filter({ hasNotText: en.devices.current }).all()) {
    await other.getByRole('button', { name: en.devices.revoke, exact: true }).click();
    await here.getByRole('alertdialog').getByRole('button', { name: en.devices.confirm, exact: true }).click();
  }
  await expect(devices).toHaveCount(1);

  // 끊긴 쪽은 다음 동작에서 로그인 화면으로 가고, 이유를 듣는다.
  await there.getByRole('button', { name: en.nav.settings }).click();
  await expect(there).toHaveURL(/\/login\?redirect=/);
  await expect(there.getByText(en.login.sessionEnded)).toBeVisible();
});

test('a reload keeps the user signed in', async ({ page, request }) => {
  await createUserWithPassword(request, 'reloader', 'correct horse battery');

  await page.goto('/login');
  await signIn(page, 'reloader', 'correct horse battery');
  await expect(page).toHaveURL(/\/tasks$/);

  await page.reload();

  await expect(page).toHaveURL(/\/tasks$/);
  await expect(page.getByRole('heading', { name: en.tasks.title })).toBeVisible();
  await expect(page.getByRole('button', { name: en.nav.settings })).toBeVisible();
});
