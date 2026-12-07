<script setup lang="ts">
import type { ServerInfo } from '@rana/api-client';
import { RioButton } from '@rio-m3e/vue';
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';

import DevicesPanel from '../components/DevicesPanel.vue';
import { useLogout } from '../logout';
import { useSession } from '../session';

const { t } = useI18n();
const session = useSession();
const router = useRouter();
const { logout, loggingOut, logoutError } = useLogout();

const info = ref<ServerInfo>();
const failed = ref(false);

async function load() {
  failed.value = false;
  try {
    info.value = await session.api.serverInfo();
  } catch {
    info.value = undefined;
    failed.value = true;
  }
}

onMounted(load);
</script>

<template>
  <h1>{{ t('settings.title') }}</h1>

  <section class="account">
    <h2>{{ t('account.title') }}</h2>
    <p>{{ t('account.signedInAs', { username: session.state.user?.username ?? '' }) }}</p>
    <div class="actions">
      <RioButton variant="tonal" @click="router.push({ path: '/change-password', query: { redirect: '/settings' } })">
        {{ t('account.changePassword') }}
      </RioButton>
      <RioButton variant="text" class="logout" :disabled="loggingOut" @click="logout">{{ t('account.logout') }}</RioButton>
    </div>
    <p v-if="logoutError" class="error" role="alert">{{ logoutError }}</p>
  </section>

  <DevicesPanel />

  <section class="server">
    <p v-if="info">{{ t('settings.serverVersion') }}: {{ info.serverVersion }}</p>
    <p v-else-if="failed">{{ t('settings.serverUnreachable') }}</p>
    <RioButton variant="tonal" @click="load">{{ t('settings.refresh') }}</RioButton>
  </section>
</template>

<style scoped>
.actions {
  display: flex;
  gap: 8px;
}

.error {
  color: var(--rio-color-error, #b3261e);
}
</style>
