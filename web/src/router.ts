import { createRouter, createWebHistory } from 'vue-router';

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', redirect: '/tasks' },
    { path: '/tasks', component: () => import('./views/TasksView.vue') },
    { path: '/settings', component: () => import('./views/SettingsView.vue') },
  ],
});
