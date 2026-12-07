import { ApiError, type ApiClient, type User } from '@rana/api-client';
import { inject, reactive, type InjectionKey } from 'vue';

export interface SessionState {
  /** 로그인한 사용자. 로그인하지 않았으면 null */
  user: User | null;
  /** 쓰던 중에 세션이 끝나 로그인 화면으로 왔는가 (로그인 화면이 안내 문구를 보인다) */
  ended: boolean;
}

/**
 * 웹의 로그인 상태. API 클라이언트는 이것이 만든다: 세션이 끝났다는 알림(401)을 받아야 하기 때문이다.
 * 웹에는 재발급 단계가 없다. 서버가 요청마다 세션을 밀어 주므로, 401이면 세션이 정말 끝난 것이다.
 */
export function createSession(makeApi: (onUnauthorized: () => void) => ApiClient) {
  const state = reactive<SessionState>({ user: null, ended: false });
  const endedListeners: (() => void)[] = [];

  const api = makeApi(() => {
    state.user = null;
    state.ended = true;
    endedListeners.forEach((listener) => listener());
  });

  let restoring: Promise<void> | undefined;

  return {
    api,
    state,

    /**
     * 앱을 열 때 로그인되어 있는지 본다. 라우터는 이것이 끝날 때까지 첫 화면을 정하지 않는다
     * (로그인 화면이 잠깐 보였다가 사라지는 일이 없게). 서버에 닿지 못해도 로그인하지 않은 것으로 보고 앱은 뜬다.
     */
    restore(): Promise<void> {
      restoring ??= api.me().then(
        (user) => {
          state.user = user;
        },
        (error: unknown) => {
          state.user = null;
          if (!(error instanceof ApiError && error.status === 401)) {
            console.warn('Could not check the sign-in state.', error);
          }
        },
      );
      return restoring;
    },

    async login(username: string, password: string): Promise<User> {
      const user = await api.login(username, password);
      state.user = user;
      state.ended = false;
      return user;
    },

    /** 실패하면(서버에 닿지 못함) 던지고 로그인 상태를 유지한다. 서버 세션이 살아 있는데 화면만 로그아웃되면 안 된다. */
    async logout(): Promise<void> {
      try {
        await api.logout();
      } catch (error) {
        // 이미 끝난 세션이면 로그아웃된 것과 같다. 스스로 로그아웃했으니 "세션이 끝났다"는 안내는 보이지 않는다.
        if (!(error instanceof ApiError && error.status === 401)) {
          throw error;
        }
      }
      state.user = null;
      state.ended = false;
    },

    async changePassword(currentPassword: string, newPassword: string): Promise<void> {
      await api.changePassword(currentPassword, newPassword);
      if (state.user) {
        state.user = { ...state.user, mustChangePassword: false };
      }
    },

    /** 이 기기의 세션을 기기 목록에서 끊었을 때. 서버가 쿠키를 지웠으니 로그아웃과 같다. */
    signedOutHere() {
      state.user = null;
    },

    onEnded(listener: () => void) {
      endedListeners.push(listener);
    },
  };
}

export type Session = ReturnType<typeof createSession>;

export const sessionKey: InjectionKey<Session> = Symbol('session');

export function useSession(): Session {
  const session = inject(sessionKey);
  if (!session) {
    throw new Error('The session is not provided. Call app.provide(sessionKey, session).');
  }
  return session;
}

/**
 * 로그인 뒤에 돌아갈 곳. 같은 사이트의 경로만 받는다. //evil.com이나 https://evil.com으로 보내면
 * 로그인 화면이 남의 사이트로 넘기는 통로(오픈 리다이렉트)가 된다.
 */
export function safeRedirect(value: unknown): string {
  if (typeof value !== 'string' || !value.startsWith('/') || value.startsWith('//') || value.startsWith('/\\')) {
    return '/';
  }

  try {
    const base = 'http://rana.invalid';
    return new URL(value, base).origin === base ? value : '/';
  } catch {
    return '/';
  }
}

export interface RouteTarget {
  path: string;
  fullPath: string;
  query: Record<string, unknown>;
  meta: { public?: boolean };
}

/** true면 그대로 간다. 문자열이나 위치를 주면 그리로 보낸다. */
export type RouteDecision = true | string | { path: string; query: Record<string, string> };

/** 경로를 바꿀 때마다 부른다. 로그인과 비밀번호 변경이 필요하면 그 화면으로 보낸다. */
export function decideRoute(to: RouteTarget, user: User | null): RouteDecision {
  if (to.meta.public) {
    return user ? safeRedirect(to.query['redirect']) : true;
  }

  if (!user) {
    return to.fullPath === '/' ? '/login' : { path: '/login', query: { redirect: to.fullPath } };
  }

  if (user.mustChangePassword && to.path !== '/change-password') {
    return to.fullPath === '/' ? '/change-password' : { path: '/change-password', query: { redirect: to.fullPath } };
  }

  return true;
}
