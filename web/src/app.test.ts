import { ApiError, NetworkError, type User } from '@rana/api-client';
import { messages } from '@rana/ui';
import { flushPromises, type DOMWrapper, type VueWrapper } from '@vue/test-utils';
import { afterEach, describe, expect, it } from 'vitest';

import { aDevice, aUser, arrivedAt, fakeApi, mountApp } from './test/harness';

const ko = messages.ko;
const fill = (text: string, params: Record<string, string | number> = {}) =>
  Object.entries(params).reduce((result, [key, value]) => result.replace(`{${key}}`, String(value)), text);

let mounted: VueWrapper | undefined;
afterEach(() => {
  mounted?.unmount();
  mounted = undefined;
  document.body.innerHTML = '';
});

async function open(path: string, api = fakeApi(), options?: { waitForRoute?: boolean }) {
  const app = await mountApp(path, api, options);
  mounted = app.wrapper;
  return app;
}

function input(wrapper: VueWrapper, name: string) {
  return wrapper.get<HTMLInputElement>(`input[name="${name}"]`);
}

function button(within: { findAll(selector: string): DOMWrapper<Element>[] }, text: string) {
  const found = within.findAll('button').find((b) => b.text() === text);
  if (!found) {
    throw new Error(`no button "${text}"`);
  }
  return found;
}

/** 확인 대화 상자의 확인 버튼. 대화 상자는 문서 맨 위층에 그려질 수 있어 문서에서 찾는다. */
async function confirmDialog() {
  const confirm = document.querySelector<HTMLButtonElement>('button.confirm');
  if (!confirm) {
    throw new Error('no confirm button');
  }
  confirm.click();
  await flushPromises();
}

function alertText(wrapper: VueWrapper) {
  return wrapper.find('[role="alert"]').text();
}

async function signIn(wrapper: VueWrapper, username = 'web', password = 'correct horse') {
  await input(wrapper, 'username').setValue(username);
  await input(wrapper, 'password').setValue(password);
  await wrapper.get('form').trigger('submit');
  await flushPromises();
}

describe('starting the app', () => {
  it('draws nothing until it knows whether the user is signed in', async () => {
    const api = fakeApi();
    let finish: (user: User) => void = () => undefined;
    api.me.mockImplementation(() => new Promise<User>((resolve) => (finish = resolve)));

    const { wrapper, router } = await open('/settings', api, { waitForRoute: false });
    expect(wrapper.text()).toBe('');

    finish(aUser());
    await arrivedAt(router, '/settings');
    expect(wrapper.get('h1').text()).toBe(ko.settings.title);
  });
});

describe('routing', () => {
  it('a signed-out visitor signs in and comes back to where they were going', async () => {
    const { wrapper, router, api } = await open('/settings', fakeApi(null));
    await arrivedAt(router, '/login');
    expect(router.currentRoute.value.query['redirect']).toBe('/settings');

    await signIn(wrapper);

    expect(api.login).toHaveBeenCalledWith('web', 'correct horse');
    await arrivedAt(router, '/settings');
  });

  it('a signed-in user who opens the sign-in page is sent on', async () => {
    const { router } = await open('/login');
    await arrivedAt(router, '/tasks');
  });

  it('a user who must change the password can go nowhere else until they do', async () => {
    const api = fakeApi(aUser({ mustChangePassword: true }));
    const { wrapper, router } = await open('/settings', api);
    await arrivedAt(router, '/change-password');
    expect(wrapper.find('header').exists()).toBe(false);
    expect(wrapper.text()).toContain(ko.password.required);

    await router.push('/tasks');
    await arrivedAt(router, '/change-password');

    await input(wrapper, 'current-password').setValue('one-time-pass');
    await input(wrapper, 'new-password').setValue('brand new password');
    await input(wrapper, 'confirm-password').setValue('brand new password');
    await wrapper.get('form').trigger('submit');
    await flushPromises();

    expect(api.changePassword).toHaveBeenCalledWith('one-time-pass', 'brand new password');
    // 마지막으로 가려던 곳으로 간다.
    await arrivedAt(router, '/tasks');
    expect(wrapper.find('header').exists()).toBe(true);
  });
});

describe('sign-in page', () => {
  it('does not send an empty form', async () => {
    const { wrapper, api } = await open('/login', fakeApi(null));

    await wrapper.get('form').trigger('submit');
    await input(wrapper, 'username').setValue('web');
    await wrapper.get('form').trigger('submit');

    expect(api.login).not.toHaveBeenCalled();
  });

  it('sends once while a sign-in is on its way', async () => {
    const api = fakeApi(null);
    let finish: (user: User) => void = () => undefined;
    api.login.mockImplementation(() => new Promise<User>((resolve) => (finish = resolve)));
    const { wrapper, router } = await open('/login', api);

    await signIn(wrapper);
    expect(button(wrapper, ko.login.submit).attributes('disabled')).toBeDefined();
    await wrapper.get('form').trigger('submit');
    expect(api.login).toHaveBeenCalledTimes(1);

    finish(aUser());
    await arrivedAt(router, '/tasks');
  });

  it('wrong credentials: says so and empties only the password', async () => {
    const api = fakeApi(null);
    api.login.mockRejectedValue(new ApiError(401, 'invalid_credentials'));
    const { wrapper } = await open('/login', api);

    await signIn(wrapper);

    expect(alertText(wrapper)).toBe(ko.errors.invalid_credentials);
    expect(input(wrapper, 'username').element.value).toBe('web');
    expect(input(wrapper, 'password').element.value).toBe('');
  });

  it.each([
    ['an expired one-time password', new ApiError(401, 'one_time_password_expired'), ko.errors.one_time_password_expired],
    ['an unreachable server', new NetworkError(new TypeError('Failed to fetch')), ko.errors.network],
  ])('%s has its own message', async (_, error, message) => {
    const api = fakeApi(null);
    api.login.mockRejectedValue(error);
    const { wrapper } = await open('/login', api);

    await signIn(wrapper);

    expect(alertText(wrapper)).toBe(message);
    expect(input(wrapper, 'password').element.value).toBe('correct horse');
  });

  it('fields tell password managers what they are', async () => {
    const { wrapper } = await open('/login', fakeApi(null));

    expect(input(wrapper, 'username').attributes('autocomplete')).toBe('username');
    expect(input(wrapper, 'password').attributes('type')).toBe('password');
    expect(input(wrapper, 'password').attributes('autocomplete')).toBe('current-password');
  });
});

describe('changing the password', () => {
  async function submit(wrapper: VueWrapper, next = 'brand new password', confirm = next) {
    await input(wrapper, 'current-password').setValue('old password');
    await input(wrapper, 'new-password').setValue(next);
    await input(wrapper, 'confirm-password').setValue(confirm);
    await wrapper.get('form').trigger('submit');
    await flushPromises();
  }

  it('does not send when the confirmation differs', async () => {
    const { wrapper, api } = await open('/change-password');

    await submit(wrapper, 'brand new password', 'brand new passw0rd');

    expect(api.changePassword).not.toHaveBeenCalled();
    expect(alertText(wrapper)).toBe(ko.password.mismatch);
  });

  it.each([
    [new ApiError(400, 'password_too_short', { min: 8 }), fill(ko.errors.password_too_short, { min: 8 })],
    [new ApiError(400, 'password_too_long', { max: 128 }), fill(ko.errors.password_too_long, { max: 128 })],
    [new ApiError(400, 'current_password_invalid'), ko.errors.current_password_invalid],
    [new ApiError(400, 'password_unchanged'), ko.errors.password_unchanged],
    [new ApiError(423, 'account_locked'), ko.errors.account_locked],
  ])('shows the reason for $code', async (error, message) => {
    const api = fakeApi();
    api.changePassword.mockRejectedValue(error);
    const { wrapper, router } = await open('/change-password', api);

    await submit(wrapper);

    expect(alertText(wrapper)).toBe(message);
    expect(router.currentRoute.value.path).toBe('/change-password');
  });

  it('new password fields are marked as new', async () => {
    const { wrapper } = await open('/change-password');

    expect(input(wrapper, 'current-password').attributes('autocomplete')).toBe('current-password');
    expect(input(wrapper, 'new-password').attributes('autocomplete')).toBe('new-password');
    expect(input(wrapper, 'confirm-password').attributes('autocomplete')).toBe('new-password');
  });
});

describe('signing out', () => {
  it('goes to the sign-in page without the ended-session notice', async () => {
    const { wrapper, router, api } = await open('/settings');

    await button(wrapper, ko.account.logout).trigger('click');

    expect(api.logout).toHaveBeenCalled();
    await arrivedAt(router, '/login');
    expect(wrapper.find('header').exists()).toBe(false);
    expect(wrapper.text()).not.toContain(ko.login.sessionEnded);
  });

  it('signing out of a session that already ended just goes to the sign-in page', async () => {
    const api = fakeApi();
    api.logout.mockRejectedValue(new ApiError(401, 'unauthorized'));
    const { wrapper, router } = await open('/settings', api);

    await button(wrapper, ko.account.logout).trigger('click');

    await arrivedAt(router, '/login');
    expect(router.currentRoute.value.query['redirect']).toBeUndefined();
    expect(wrapper.text()).not.toContain(ko.login.sessionEnded);
  });

  it('stays signed in when the server could not be told', async () => {
    const api = fakeApi();
    api.logout.mockRejectedValue(new NetworkError(new TypeError('Failed to fetch')));
    const { wrapper, router } = await open('/settings', api);

    await button(wrapper, ko.account.logout).trigger('click');
    await flushPromises();

    expect(router.currentRoute.value.path).toBe('/settings');
    expect(wrapper.find('header').exists()).toBe(true);
    expect(alertText(wrapper)).toBe(ko.errors.network);
  });
});

describe('signing out before changing the password', () => {
  // 공용 PC에서 일회용 비밀번호로 들어왔다가 지금은 바꾸지 않고 떠나는 경우
  it('is possible from the change-password page', async () => {
    const { wrapper, router, api } = await open('/tasks', fakeApi(aUser({ mustChangePassword: true })));
    await arrivedAt(router, '/change-password');

    await button(wrapper, ko.account.logout).trigger('click');

    expect(api.logout).toHaveBeenCalled();
    expect(api.changePassword).not.toHaveBeenCalled();
    await arrivedAt(router, '/login');
  });

  it('keeps the user signed in when the server could not be told', async () => {
    const api = fakeApi(aUser({ mustChangePassword: true }));
    api.logout.mockRejectedValue(new NetworkError(new TypeError('Failed to fetch')));
    const { wrapper, router } = await open('/tasks', api);
    await arrivedAt(router, '/change-password');

    await button(wrapper, ko.account.logout).trigger('click');
    await flushPromises();

    expect(router.currentRoute.value.path).toBe('/change-password');
    expect(alertText(wrapper)).toBe(ko.errors.network);
  });

  it('is not offered on a change the user chose to make', async () => {
    const { wrapper } = await open('/change-password');

    expect(wrapper.findAll('button').some((b) => b.text() === ko.account.logout)).toBe(false);
  });
});

describe('signed-in devices', () => {
  const laptop = aDevice({ id: 's2', client: 'desktop', clientName: 'work laptop', userAgent: null, current: false, lastSeenAt: '2026-12-07T03:30:00Z' });

  function device(wrapper: VueWrapper, id: string) {
    return wrapper.get(`[data-device="${id}"]`);
  }

  it('shows this device and the others, with times in the user time zone', async () => {
    const api = fakeApi(aUser({ timeZone: 'Asia/Seoul' }));
    api.sessions.mockResolvedValue([aDevice(), laptop]);
    const { wrapper } = await open('/settings', api);

    expect(device(wrapper, 's1').text()).toContain(ko.devices.current);
    expect(device(wrapper, 's2').text()).not.toContain(ko.devices.current);
    expect(device(wrapper, 's2').text()).toContain(ko.devices.desktop);
    expect(device(wrapper, 's2').text()).toContain('work laptop');
    // 03:30 UTC는 서울 12:30이다.
    const seoul = new Intl.DateTimeFormat('ko', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Seoul' }).format(new Date(laptop.lastSeenAt));
    expect(seoul).toContain('12:30');
    expect(device(wrapper, 's2').text()).toContain(fill(ko.devices.lastSeen, { time: seoul }));
  });

  it('signs another device out after confirming', async () => {
    const api = fakeApi();
    api.sessions.mockResolvedValue([aDevice(), laptop]);
    const { wrapper } = await open('/settings', api);

    await button(device(wrapper, 's2'), ko.devices.revoke).trigger('click');
    expect(api.revokeSession).not.toHaveBeenCalled();
    await confirmDialog();

    expect(api.revokeSession).toHaveBeenCalledWith('s2');
    expect(wrapper.find('[data-device="s2"]').exists()).toBe(false);
    expect(wrapper.find('[data-device="s1"]').exists()).toBe(true);
  });

  it('signing this device out is the same as signing out', async () => {
    const { wrapper, router, api } = await open('/settings');

    await button(device(wrapper, 's1'), ko.devices.revokeCurrent).trigger('click');

    expect(api.revokeSession).toHaveBeenCalledWith('s1');
    await arrivedAt(router, '/login');
    expect(wrapper.text()).not.toContain(ko.login.sessionEnded);
  });

  it('reloads the list when the device was already gone', async () => {
    const api = fakeApi();
    api.sessions.mockResolvedValueOnce([aDevice(), laptop]).mockResolvedValueOnce([aDevice()]);
    api.revokeSession.mockRejectedValue(new ApiError(404, 'session_not_found'));
    const { wrapper } = await open('/settings', api);

    await button(device(wrapper, 's2'), ko.devices.revoke).trigger('click');
    await confirmDialog();

    expect(api.sessions).toHaveBeenCalledTimes(2);
    expect(wrapper.find('[data-device="s2"]').exists()).toBe(false);
    expect(wrapper.find('[role="alert"]').exists()).toBe(false);
  });
});

describe('a session that ends while in use', () => {
  it('goes to the sign-in page, says why, and comes back after signing in', async () => {
    const { wrapper, router, endSession } = await open('/settings');

    endSession();

    await arrivedAt(router, '/login');
    expect(router.currentRoute.value.query['redirect']).toBe('/settings');
    expect(wrapper.text()).toContain(ko.login.sessionEnded);

    await signIn(wrapper);
    await arrivedAt(router, '/settings');
  });
});
