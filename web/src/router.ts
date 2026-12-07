import { createRouter, createWebHistory, type RouteRecordRaw, type RouterHistory } from 'vue-router';

import { decideRoute, type Session } from './session';

declare module 'vue-router' {
  interface RouteMeta {
    /** 로그인하지 않아도 보이는 화면 (로그인 화면). 로그인한 사용자는 돌아갈 곳으로 보낸다. */
    public?: boolean;
  }
}

export const routes: RouteRecordRaw[] = [
  { path: '/', redirect: '/tasks' },
  { path: '/login', component: () => import('./views/LoginView.vue'), meta: { public: true } },
  { path: '/change-password', component: () => import('./views/ChangePasswordView.vue') },
  { path: '/tasks', component: () => import('./views/TasksView.vue') },
  { path: '/settings', component: () => import('./views/SettingsView.vue') },
];

export function createAppRouter(session: Session, history: RouterHistory = createWebHistory()) {
  const router = createRouter({ history, routes });

  // 앱을 연 뒤 첫 이동은 로그인 확인(/me)이 끝날 때까지 기다린다. 그 전에는 아무 화면도 그리지 않는다.
  router.beforeEach(async (to) => {
    await session.restore();
    return decideRoute(to, session.state.user);
  });

  // 쓰던 중에 세션이 끝나면(401) 지금 화면을 돌아갈 곳으로 적어 로그인 화면으로 보낸다.
  session.onEnded(() => {
    const decision = decideRoute(router.currentRoute.value, null);
    if (decision !== true) {
      void router.push(decision);
    }
  });

  return router;
}
