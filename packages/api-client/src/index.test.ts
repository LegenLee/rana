import { describe, expect, it, vi } from 'vitest';

import { ApiError, createApiClient, NetworkError } from './index';

interface Call {
  method: string;
  path: string;
  headers: Record<string, string>;
  body?: unknown;
}

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/problem+json' } });

const problem = (status: number, code: string, extra: object = {}) => json(status, { status, code, ...extra });

/** 경로별로 답을 정하는 가짜 서버. 받은 요청을 calls에 남긴다. */
function fakeServer(handle: (call: Call, index: number) => Response | Promise<Response>) {
  const calls: Call[] = [];
  const fetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const call: Call = {
      method: init?.method ?? 'GET',
      path: String(input),
      headers: (init?.headers ?? {}) as Record<string, string>,
      body: init?.body ? JSON.parse(String(init.body)) : undefined,
    };
    calls.push(call);
    return handle(call, calls.length - 1);
  });
  return { calls, fetch: fetch as unknown as typeof globalThis.fetch };
}

const user = { id: 'u1', username: 'web', name: null, email: null, isAdmin: false, mustChangePassword: false, locale: null, timeZone: null };

describe('CSRF', () => {
  it('only requests that change state carry the token', async () => {
    let issued = 0;
    const server = fakeServer(({ path }) =>
      path === '/api/v1/auth/csrf' ? json(200, { token: `t${++issued}` }) : path.endsWith('/sessions') ? json(200, []) : new Response(null, { status: 204 }),
    );
    const api = createApiClient({ fetch: server.fetch });

    await api.sessions();
    await api.revokeSession('s1');
    await api.revokeSession('s2');

    const [list, csrf, first, second] = server.calls;
    expect(list?.headers['X-CSRF-TOKEN']).toBeUndefined();
    expect(csrf?.path).toBe('/api/v1/auth/csrf');
    expect(first?.headers['X-CSRF-TOKEN']).toBe('t1');
    // 받은 토큰은 다시 쓴다.
    expect(second?.headers['X-CSRF-TOKEN']).toBe('t1');
    expect(server.calls).toHaveLength(4);
  });

  it('concurrent requests fetch the token once', async () => {
    const server = fakeServer(({ path }) => (path === '/api/v1/auth/csrf' ? json(200, { token: 't' }) : new Response(null, { status: 204 })));
    const api = createApiClient({ fetch: server.fetch });

    await Promise.all([api.revokeSession('a'), api.revokeSession('b'), api.logout()]);

    expect(server.calls.filter((c) => c.path === '/api/v1/auth/csrf')).toHaveLength(1);
  });

  it('login and logout drop the token because it is bound to the user', async () => {
    let issued = 0;
    const server = fakeServer(({ path }) => {
      if (path === '/api/v1/auth/csrf') return json(200, { token: `t${++issued}` });
      if (path === '/api/v1/auth/login') return json(200, { user, tokens: null });
      return new Response(null, { status: 204 });
    });
    const api = createApiClient({ fetch: server.fetch });

    await api.revokeSession('a');
    await api.login('web', 'pw');
    await api.revokeSession('b');
    await api.logout();
    await api.revokeSession('c');

    const tokens = server.calls.filter((c) => c.method === 'DELETE').map((c) => c.headers['X-CSRF-TOKEN']);
    expect(tokens).toEqual(['t1', 't2', 't3']);
    // 로그인 요청 자체에는 CSRF가 없다 (서버도 요구하지 않는다).
    expect(server.calls.find((c) => c.path === '/api/v1/auth/login')?.headers['X-CSRF-TOKEN']).toBeUndefined();
  });

  it('a stale token is replaced and the request is sent again once', async () => {
    let issued = 0;
    const server = fakeServer(({ path, headers }) => {
      if (path === '/api/v1/auth/csrf') return json(200, { token: `t${++issued}` });
      return headers['X-CSRF-TOKEN'] === 't1' ? problem(400, 'csrf_token_invalid') : new Response(null, { status: 204 });
    });
    const api = createApiClient({ fetch: server.fetch });

    await api.revokeSession('a');

    expect(server.calls.map((c) => `${c.method} ${c.headers['X-CSRF-TOKEN'] ?? ''}`)).toEqual(['GET ', 'DELETE t1', 'GET ', 'DELETE t2']);
  });

  it('gives up when the new token is refused as well', async () => {
    const server = fakeServer(({ path }) => (path === '/api/v1/auth/csrf' ? json(200, { token: 't' }) : problem(400, 'csrf_token_invalid')));
    const api = createApiClient({ fetch: server.fetch });

    await expect(api.revokeSession('a')).rejects.toMatchObject({ code: 'csrf_token_invalid' });
    expect(server.calls.filter((c) => c.method === 'DELETE')).toHaveLength(2);
  });
});

describe('errors', () => {
  it('problem bodies become ApiError with code and params', async () => {
    const server = fakeServer(() => problem(400, 'password_too_short', { params: { min: 8 }, detail: '8자 이상' }));
    const api = createApiClient({ fetch: server.fetch });

    const error = await api.login('web', 'pw').catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({ status: 400, code: 'password_too_short', params: { min: 8 }, detail: '8자 이상' });
  });

  it('a body that is not a problem becomes code unknown', async () => {
    const server = fakeServer(() => new Response('<html>Bad Gateway</html>', { status: 502, headers: { 'Content-Type': 'text/html' } }));
    const api = createApiClient({ fetch: server.fetch });

    await expect(api.me()).rejects.toMatchObject({ status: 502, code: 'unknown' });
  });

  it('an unreachable server is a NetworkError', async () => {
    const api = createApiClient({ fetch: () => Promise.reject(new TypeError('Failed to fetch')) });

    await expect(api.me()).rejects.toBeInstanceOf(NetworkError);
  });
});

describe('ended sessions', () => {
  it('many 401s at once report the end only once, and again after the next login', async () => {
    let signedIn = true;
    const server = fakeServer(({ path }) => {
      if (path === '/api/v1/auth/login') return json(200, { user, tokens: null });
      return signedIn ? json(200, []) : problem(401, 'unauthorized');
    });
    const onUnauthorized = vi.fn();
    const api = createApiClient({ fetch: server.fetch, onUnauthorized });

    signedIn = false;
    await Promise.allSettled([api.sessions(), api.sessions(), api.sessions()]);
    expect(onUnauthorized).toHaveBeenCalledTimes(1);

    await api.login('web', 'pw');
    await api.sessions().catch(() => undefined);
    expect(onUnauthorized).toHaveBeenCalledTimes(2);
  });

  it('signing out of a session that already ended is not reported as an ended session', async () => {
    let issued = 0;
    const server = fakeServer(({ path }) => (path === '/api/v1/auth/csrf' ? json(200, { token: `t${++issued}` }) : problem(401, 'unauthorized')));
    const onUnauthorized = vi.fn();
    const api = createApiClient({ fetch: server.fetch, onUnauthorized });

    await expect(api.logout()).rejects.toMatchObject({ status: 401 });
    await api.revokeSession('a').catch(() => undefined);

    // 로그아웃의 401은 알리지 않지만, 낡은 CSRF 토큰은 버린다.
    expect(onUnauthorized).toHaveBeenCalledTimes(1);
    expect(server.calls.filter((c) => c.method !== 'GET').map((c) => c.headers['X-CSRF-TOKEN'])).toEqual(['t1', 't2']);
  });

  it('a failed login or the first sign-in check is not an ended session', async () => {
    const server = fakeServer(({ path }) => problem(401, path.endsWith('/login') ? 'invalid_credentials' : 'unauthorized'));
    const onUnauthorized = vi.fn();
    const api = createApiClient({ fetch: server.fetch, onUnauthorized });

    await api.login('web', 'wrong').catch(() => undefined);
    await api.me().catch(() => undefined);

    expect(onUnauthorized).not.toHaveBeenCalled();
  });
});
