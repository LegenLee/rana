<script setup lang="ts">
import { getServerInfo, type ServerInfo } from '@rana/api-client';
import { RioButton } from '@rio-m3e/vue';
import { onMounted, ref } from 'vue';
import { useI18n } from 'vue-i18n';

const { t } = useI18n();

const info = ref<ServerInfo>();
const failed = ref(false);

async function load() {
  failed.value = false;
  try {
    info.value = await getServerInfo();
  } catch {
    info.value = undefined;
    failed.value = true;
  }
}

onMounted(load);
</script>

<template>
  <h1>{{ t('settings.title') }}</h1>
  <p v-if="info">{{ t('settings.serverVersion') }}: {{ info.serverVersion }}</p>
  <p v-else-if="failed">{{ t('settings.serverUnreachable') }}</p>
  <RioButton variant="tonal" @click="load">{{ t('settings.refresh') }}</RioButton>
</template>
