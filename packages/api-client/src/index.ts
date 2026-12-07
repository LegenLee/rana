// 라나 서버 API 클라이언트. 지금은 손으로 쓴 타입이고, 서버의 OpenAPI 문서에서 생성한 코드로 바꿀 예정이다.
// 웹은 쿠키로 인증한다: 같은 출처라 브라우저가 쿠키를 싣고, 상태를 바꾸는 요청에는 CSRF 토큰을 헤더에 싣는다.

/** GET /api/info 응답. 서버의 ServerInfo와 같은 모양이다. */
export interface ServerInfo {
  serverVersion: string;
  apiVersions: string[];
  minClientVersions: Record<string, string>;
  features: string[];
}

export type ClientKind = 'web' | 'desktop' | 'app';

/** 서버의 UserResponse */
export interface User {
  id: string;
  username: string;
  name: string | null;
  email: string | null;
  isAdmin: boolean;
  mustChangePassword: boolean;
  locale: string | null;
  timeZone: string | null;
}

/** 서버의 SessionResponse (로그인된 기기 하나) */
export interface Session {
  id: string;
  client: ClientKind;
  clientName: string | null;
  userAgent: string | null;
  createdAt: string;
  lastSeenAt: string;
  expiresAt: string;
  current: boolean;
}

export type ProblemParams = Record<string, string | number>;

/**
 * 서버가 답한 오류. code와 params로 화면 언어의 문구를 만들고, 없는 code면 서버가 만든 detail을 쓴다.
 * 본문이 오류 모양이 아니면(프록시가 낸 502 HTML 등) code는 'unknown'이다.
 */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    readonly params: ProblemParams = {},
    readonly detail?: string,
  ) {
    super(`${status} ${code}`);
    this.name = 'ApiError';
  }
}

/** 서버에 닿지 못했다 (네트워크 끊김, 서버 꺼짐). */
export class NetworkError extends Error {
  constructor(cause: unknown) {
    super('The server could not be reached.', { cause });
    this.name = 'NetworkError';
  }
}

export interface ClientOptions {
  /** 서버 주소. 비우면 현재 페이지와 같은 출처로 요청한다 (웹). */
  baseUrl?: string;
  fetch?: typeof globalThis.fetch;
  /**
   * 로그인한 채로 보낸 요청이 401을 받았을 때 한 번 부른다. 세션이 끝났다는 뜻이다
   * (오래 쓰지 않음, 90일 상한, 다른 기기에서 끊음, 비밀번호 변경). 다시 로그인하면 다시 부를 수 있다.
   */
  onUnauthorized?: () => void;
}

type Method = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';

interface SendOptions {
  body?: unknown;
  /** 로그인한 채로 보내는 요청인가. 상태를 바꾸면 CSRF 토큰을 싣는다. 로그인 실패나 처음의 로그인 확인은 아니다. */
  signedIn?: boolean;
  /** 401을 "세션이 끝남"으로 알릴지. 기본은 signedIn과 같다. 로그아웃은 알리지 않는다 (스스로 끝내는 것이다). */
  notifyUnauthorized?: boolean;
}

export type ApiClient = ReturnType<typeof createApiClient>;

export function createApiClient(options: ClientOptions = {}) {
  const baseUrl = options.baseUrl ?? '';
  // 나중에 바뀐 globalThis.fetch(테스트의 가짜 등)도 쓰도록 부를 때 찾는다.
  const fetchFn: typeof globalThis.fetch = options.fetch ?? ((input, init) => globalThis.fetch(input, init));

  let csrfToken: string | undefined;
  let pendingCsrf: Promise<string> | undefined;
  let unauthorizedNotified = false;

  /** CSRF 토큰은 로그인한 사용자에 묶이므로, 로그인하거나 로그아웃하면 버린다. */
  function forgetCsrf() {
    csrfToken = undefined;
    pendingCsrf = undefined;
  }

  // 동시에 여러 요청이 토큰을 찾아도 한 번만 받는다.
  function ensureCsrf(): Promise<string> {
    if (csrfToken) {
      return Promise.resolve(csrfToken);
    }

    pendingCsrf ??= request<{ token: string }>('GET', '/api/v1/auth/csrf', { signedIn: true })
      .then(({ token }) => (csrfToken = token))
      .finally(() => (pendingCsrf = undefined));
    return pendingCsrf;
  }

  async function request<T>(method: Method, path: string, send: SendOptions = {}, retried = false): Promise<T> {
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (send.body !== undefined) {
      headers['Content-Type'] = 'application/json';
    }

    const changesState = method !== 'GET';
    if (changesState && send.signedIn) {
      headers['X-CSRF-TOKEN'] = await ensureCsrf();
    }

    let response: Response;
    try {
      response = await fetchFn(`${baseUrl}${path}`, {
        method,
        headers,
        body: send.body === undefined ? undefined : JSON.stringify(send.body),
      });
    } catch (error) {
      throw new NetworkError(error);
    }

    if (response.ok) {
      return (response.status === 204 ? undefined : await response.json()) as T;
    }

    const error = await toApiError(response);
    if (error.code === 'csrf_token_invalid' && changesState && send.signedIn && !retried) {
      // 토큰이 낡았다 (다른 사용자로 다시 로그인 등). 새로 받아 한 번만 다시 보낸다.
      forgetCsrf();
      return request<T>(method, path, send, true);
    }

    if (error.status === 401 && send.signedIn) {
      forgetCsrf();
      if ((send.notifyUnauthorized ?? true) && !unauthorizedNotified) {
        unauthorizedNotified = true;
        options.onUnauthorized?.();
      }
    }

    throw error;
  }

  function signedIn() {
    forgetCsrf();
    unauthorizedNotified = false;
  }

  return {
    serverInfo: () => request<ServerInfo>('GET', '/api/info'),

    /** 로그인 여부 확인. 로그인하지 않았으면 status 401인 ApiError를 던진다 (세션 끝남으로 알리지 않는다). */
    me: () => request<User>('GET', '/api/v1/me'),

    async login(username: string, password: string): Promise<User> {
      const { user } = await request<{ user: User }>('POST', '/api/v1/auth/login', {
        body: { username, password, client: 'web' satisfies ClientKind },
      });
      signedIn();
      return user;
    },

    /** 세션이 이미 끝났으면 401인 ApiError를 던지지만, 세션이 끝났다고 알리지는 않는다. */
    async logout(): Promise<void> {
      await request<void>('POST', '/api/v1/auth/logout', { signedIn: true, notifyUnauthorized: false });
      forgetCsrf();
    },

    changePassword: (currentPassword: string, newPassword: string) =>
      request<void>('POST', '/api/v1/auth/change-password', { signedIn: true, body: { currentPassword, newPassword } }),

    sessions: () => request<Session[]>('GET', '/api/v1/me/sessions', { signedIn: true }),

    revokeSession: (id: string) => request<void>('DELETE', `/api/v1/me/sessions/${encodeURIComponent(id)}`, { signedIn: true }),
  };
}

async function toApiError(response: Response): Promise<ApiError> {
  let body: unknown;
  try {
    body = await response.json();
  } catch {
    // 본문이 JSON이 아니다 (프록시 오류 페이지 등).
  }

  if (body && typeof body === 'object' && 'code' in body && typeof body.code === 'string') {
    const params = 'params' in body && body.params && typeof body.params === 'object' ? (body.params as ProblemParams) : {};
    const detail = 'detail' in body && typeof body.detail === 'string' ? body.detail : undefined;
    return new ApiError(response.status, body.code, params, detail);
  }

  return new ApiError(response.status, 'unknown');
}
