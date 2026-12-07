<script setup lang="ts">
import { ApiError, type Session as Device } from '@rana/api-client';
import { RioButton, RioDialog, RioList, RioListItem } from '@rio-m3e/vue';
import { computed, onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';

import { errorMessage } from '../errors';
import { useSession } from '../session';

const { t, te, locale } = useI18n();
const session = useSession();
const router = useRouter();

const devices = ref<Device[]>();
const error = ref<string>();
const confirming = ref<Device>();

const dialogOpen = computed({
  get: () => confirming.value !== undefined,
  set: (open) => {
    if (!open) {
      confirming.value = undefined;
    }
  },
});

async function load() {
  try {
    devices.value = await session.api.sessions();
    error.value = undefined;
  } catch (caught) {
    error.value = errorMessage(t, te, caught);
  }
}

onMounted(load);

/** 마지막 사용 시각. 사용자가 정한 시간대로, 없으면 브라우저의 시간대로 보인다. */
function lastSeen(device: Device) {
  const format = new Intl.DateTimeFormat(locale.value, {
    dateStyle: 'medium',
    timeStyle: 'short',
    timeZone: session.state.user?.timeZone ?? undefined,
  });
  return t('devices.lastSeen', { time: format.format(new Date(device.lastSeenAt)) });
}

function describe(device: Device) {
  return device.clientName ?? device.userAgent ?? t(`devices.${device.client}`);
}

async function revoke(device: Device) {
  confirming.value = undefined;
  try {
    await session.api.revokeSession(device.id);
    if (device.current) {
      // 서버가 이 브라우저의 쿠키를 지웠다. 로그아웃과 같다.
      session.signedOutHere();
      await router.replace('/login');
      return;
    }

    devices.value = devices.value?.filter((d) => d.id !== device.id);
  } catch (caught) {
    if (caught instanceof ApiError && caught.code === 'session_not_found') {
      // 이미 끊긴 기기다. 목록이 낡았으니 새로 받는다.
      await load();
      return;
    }

    error.value = errorMessage(t, te, caught);
  }
}
</script>

<template>
  <section class="devices">
    <h2>{{ t('devices.title') }}</h2>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
    <RioList v-if="devices">
      <RioListItem v-for="device in devices" :key="device.id" :data-device="device.id">
        {{ t(`devices.${device.client}`) }}
        <strong v-if="device.current" class="current">{{ t('devices.current') }}</strong>
        <template #supporting>
          <span class="name">{{ describe(device) }}</span>
          · <span class="last-seen">{{ lastSeen(device) }}</span>
        </template>
        <template #trailing>
          <RioButton v-if="device.current" variant="text" @click="revoke(device)">{{ t('devices.revokeCurrent') }}</RioButton>
          <RioButton v-else variant="text" @click="confirming = device">{{ t('devices.revoke') }}</RioButton>
        </template>
      </RioListItem>
    </RioList>
    <RioDialog v-model:open="dialogOpen" :headline="t('devices.confirmTitle')">
      {{ t('devices.confirmBody') }}
      <template #actions>
        <RioButton variant="text" @click="confirming = undefined">{{ t('devices.cancel') }}</RioButton>
        <RioButton variant="text" class="confirm" @click="confirming && revoke(confirming)">{{ t('devices.confirm') }}</RioButton>
      </template>
    </RioDialog>
  </section>
</template>

<style scoped>
.current {
  margin-left: 8px;
}

.error {
  color: var(--rio-color-error, #b3261e);
}
</style>
