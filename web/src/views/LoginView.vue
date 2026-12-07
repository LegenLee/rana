<script setup lang="ts">
import { ApiError } from '@rana/api-client';
import { RioButton, RioTextField } from '@rio-m3e/vue';
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';

import { errorMessage } from '../errors';
import { safeRedirect, useSession } from '../session';

const { t, te } = useI18n();
const session = useSession();
const route = useRoute();
const router = useRouter();

const username = ref('');
const password = ref('');
const busy = ref(false);
const error = ref<string>();

async function submit() {
  if (busy.value || !username.value.trim() || !password.value) {
    return;
  }

  busy.value = true;
  error.value = undefined;
  try {
    await session.login(username.value.trim(), password.value);
    // 비밀번호를 바꿔야 하면 라우터가 비밀번호 변경 화면으로 돌린다.
    await router.replace(safeRedirect(route.query['redirect']));
  } catch (caught) {
    error.value = errorMessage(t, te, caught);
    if (caught instanceof ApiError && caught.code === 'invalid_credentials') {
      password.value = '';
    }
  } finally {
    busy.value = false;
  }
}
</script>

<template>
  <form class="login" @submit.prevent="submit">
    <h1>{{ t('login.title') }}</h1>
    <p v-if="session.state.ended && !error" class="notice" role="status">{{ t('login.sessionEnded') }}</p>
    <RioTextField
      v-model="username"
      :label="t('login.username')"
      name="username"
      autocomplete="username"
      autocapitalize="none"
      :spellcheck="false"
      required
    />
    <RioTextField
      v-model="password"
      :label="t('login.password')"
      type="password"
      name="password"
      autocomplete="current-password"
      required
    />
    <p v-if="error" class="error" role="alert">{{ error }}</p>
    <RioButton type="submit" variant="filled" :disabled="busy">{{ t('login.submit') }}</RioButton>
  </form>
</template>

<style scoped>
.login {
  display: flex;
  flex-direction: column;
  gap: 16px;
  max-width: 360px;
  margin: 64px auto;
}

.error {
  color: var(--rio-color-error, #b3261e);
}
</style>
