<script setup lang="ts">
import { RioButton } from '@rio-m3e/vue';
import { useI18n } from 'vue-i18n';

import { useSession } from './session';

const { t } = useI18n();
const session = useSession();

/** 1단계 웹 탭. 채팅과 대시보드는 2, 3단계에서 더한다. */
const tabs = [
  { to: '/tasks', label: 'nav.tasks' },
  { to: '/settings', label: 'nav.settings' },
] as const;
</script>

<template>
  <header v-if="session.state.user && !session.state.user.mustChangePassword" class="app-header">
    <strong class="app-name">{{ t('app.name') }}</strong>
    <nav class="app-nav">
      <RouterLink v-for="tab in tabs" :key="tab.to" v-slot="{ navigate, isActive }" :to="tab.to" custom>
        <RioButton :variant="isActive ? 'tonal' : 'text'" @click="navigate">{{ t(tab.label) }}</RioButton>
      </RouterLink>
    </nav>
  </header>
  <main class="app-main">
    <RouterView />
  </main>
</template>

<style scoped>
.app-header {
  display: flex;
  align-items: center;
  gap: 16px;
  padding: 8px 16px;
}

.app-nav {
  display: flex;
  gap: 4px;
}

.app-main {
  padding: 16px;
}
</style>
