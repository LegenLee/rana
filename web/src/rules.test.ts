import { ApiError, NetworkError } from '@rana/api-client';
import { describe, expect, it } from 'vitest';

import { errorMessage } from './errors';
import { createAppI18n, pickLocale } from './i18n';
import { decideRoute, safeRedirect, type RouteTarget } from './session';
import { aUser } from './test/harness';

const route = (fullPath: string, extra: Partial<RouteTarget> = {}): RouteTarget => ({
  path: fullPath.split('?')[0] ?? fullPath,
  fullPath,
  query: {},
  meta: {},
  ...extra,
});

describe('safeRedirect', () => {
  it.each(['/tasks', '/settings?tab=devices', '/tasks#top'])('keeps a path on this site: %s', (path) => {
    expect(safeRedirect(path)).toBe(path);
  });

  it.each<[unknown, string]>([
    ['//evil.example', 'protocol-relative'],
    ['/\\evil.example', 'backslash browsers read as //'],
    ['https://evil.example/tasks', 'absolute URL'],
    ['javascript:alert(1)', 'script URL'],
    ['tasks', 'relative path'],
    ['', 'empty'],
    [undefined, 'missing'],
    [['/a', '/b'], 'repeated query value'],
  ])('falls back to / for %s (%s)', (value) => {
    expect(safeRedirect(value)).toBe('/');
  });
});

describe('decideRoute', () => {
  it('sends a signed-out visitor to sign in, remembering where they were going', () => {
    expect(decideRoute(route('/settings'), null)).toEqual({ path: '/login', query: { redirect: '/settings' } });
  });

  it('lets a signed-out visitor see the sign-in page', () => {
    expect(decideRoute(route('/login', { meta: { public: true } }), null)).toBe(true);
  });

  it('sends a signed-in user away from the sign-in page, to where they were going', () => {
    const login = route('/login?redirect=/settings', { path: '/login', query: { redirect: '/settings' }, meta: { public: true } });
    expect(decideRoute(login, aUser())).toBe('/settings');
  });

  it('does not follow a redirect to another site after sign-in', () => {
    const login = route('/login', { query: { redirect: '//evil.example' }, meta: { public: true } });
    expect(decideRoute(login, aUser())).toBe('/');
  });

  it('keeps a user who must change the password on that page', () => {
    const user = aUser({ mustChangePassword: true });
    expect(decideRoute(route('/settings'), user)).toEqual({ path: '/change-password', query: { redirect: '/settings' } });
    expect(decideRoute(route('/change-password'), user)).toBe(true);
  });

  it('lets a signed-in user go anywhere', () => {
    expect(decideRoute(route('/settings'), aUser())).toBe(true);
    expect(decideRoute(route('/change-password'), aUser())).toBe(true);
  });
});

describe('pickLocale', () => {
  it('prefers the language the user chose', () => {
    expect(pickLocale('en-US', ['ko-KR'])).toBe('en');
  });

  it('then the first browser language it supports', () => {
    expect(pickLocale(null, ['fr-FR', 'en-GB', 'ko'])).toBe('en');
  });

  it('then the default language', () => {
    expect(pickLocale('ja', ['fr', 'de'])).toBe('ko');
  });
});

describe('errorMessage', () => {
  const { t, te } = createAppI18n('en').global;

  it('builds the text from the code and params in the screen language', () => {
    const error = new ApiError(400, 'password_too_short', { min: 8 }, '비밀번호는 8자 이상이어야 합니다.');
    expect(errorMessage(t, te, error)).toBe('The password must be at least 8 characters.');
  });

  it('uses the server detail for a code it does not know yet', () => {
    expect(errorMessage(t, te, new ApiError(400, 'brand_new_code', {}, 'Server text.'))).toBe('Server text.');
  });

  it('has its own text for an unreachable server and for anything else', () => {
    expect(errorMessage(t, te, new NetworkError(new TypeError()))).toBe("Couldn't reach the server. Try again later.");
    expect(errorMessage(t, te, new ApiError(502, 'unknown'))).toBe('Something went wrong. Try again later.');
    expect(errorMessage(t, te, new Error('boom'))).toBe('Something went wrong. Try again later.');
  });
});
