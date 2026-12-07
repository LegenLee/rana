import { ApiError, type ApiClient, type Session as Device, type User } from '@rana/api-client';
import { createRio } from '@rio-m3e/vue';
import { flushPromises, mount } from '@vue/test-utils';
import { vi, type Mock } from 'vitest';
import { createMemoryHistory } from 'vue-router';

import App from '../App.vue';
import { createAppI18n } from '../i18n';
import { createAppRouter } from '../router';
import { createSession, sessionKey } from '../session';

export function aUser(overrides: Partial<User> = {}): User {
  return {
    id: 'u1',
    username: 'web',
    name: null,
    email: null,
    isAdmin: false,
    mustChangePassword: false,
    locale: null,
    timeZone: 'Asia/Seoul',
    ...overrides,
  };
}

export function aDevice(overrides: Partial<Device> = {}): Device {
  return {
    id: 's1',
    client: 'web',
    clientName: null,
    userAgent: 'Firefox',
    createdAt: '2026-12-01T00:00:00Z',
    lastSeenAt: '2026-12-07T03:30:00Z',
    expiresAt: '2026-12-21T03:30:00Z',
    current: true,
    ...overrides,
  };
}

export type FakeApi = { [K in keyof ApiClient]: Mock<ApiClient[K]> };

/** 가짜 서버 API. signedIn이 null이면 로그인하지 않은 상태로 시작한다. */
export function fakeApi(signedIn: User | null = aUser()): FakeApi {
  return {
    serverInfo: vi.fn(async () => ({ serverVersion: '0.0.0-test', apiVersions: ['v1'], minClientVersions: {}, features: [] })),
    me: vi.fn(async () => {
      if (signedIn) {
        return signedIn;
      }
      throw new ApiError(401, 'unauthorized');
    }),
    login: vi.fn(async () => aUser()),
    logout: vi.fn(async () => undefined),
    changePassword: vi.fn(async () => undefined),
    sessions: vi.fn(async () => [aDevice()]),
    revokeSession: vi.fn(async () => undefined),
  };
}

/** 앱 전체를 메모리 라우터로 띄운다. endSession()은 API 클라이언트가 401을 받은 것처럼 알린다. */
export async function mountApp(path: string, api: FakeApi, { waitForRoute = true } = {}) {
  let endSession: () => void = () => undefined;
  const session = createSession((onUnauthorized) => {
    endSession = onUnauthorized;
    return api as unknown as ApiClient;
  });
  // 실제 앱처럼 주소를 먼저 두고, 라우터가 앱에 붙을 때 그 주소로 첫 이동을 하게 한다.
  const history = createMemoryHistory();
  history.replace(path);
  const router = createAppRouter(session, history);

  const wrapper = mount(App, {
    attachTo: document.body,
    global: {
      plugins: [router, createAppI18n('ko'), createRio()],
      provide: { [sessionKey as symbol]: session },
    },
  });
  if (waitForRoute) {
    await router.isReady();
  }
  await flushPromises();
  return { wrapper, router, session, api, endSession: () => endSession() };
}

/** 라우터가 그 경로에 닿고 화면이 다시 그려질 때까지 기다린다 (화면 컴포넌트는 늦게 불러온다). 쿼리는 보지 않는다. */
export async function arrivedAt(router: ReturnType<typeof createAppRouter>, path: string) {
  await vi.waitFor(() => {
    if (router.currentRoute.value.path !== path) {
      throw new Error(`still at ${router.currentRoute.value.fullPath}, waiting for ${path}`);
    }
  });
  await flushPromises();
}
