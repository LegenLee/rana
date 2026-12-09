<script setup lang="ts">
import { RioButton, RioTextField } from '@rio-m3e/vue';
import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRoute, useRouter } from 'vue-router';

import { errorMessage } from '../errors';
import { useLogout } from '../logout';
import { safeRedirect, useSession } from '../session';

const { t, te } = useI18n();
const session = useSession();
const route = useRoute();
const router = useRouter();
/** 비밀번호를 바꿔야 하는 동안에는 다른 화면으로 갈 수 없으니, 바꾸지 않고 떠날 수 있게 여기서도 로그아웃한다 (공용 PC 등). */
const { logout, loggingOut, logoutError } = useLogout();

const current = ref('');
const next = ref('');
const confirm = ref('');
const busy = ref(false);
const error = ref<string>();

async function submit() {
  if (busy.value || !current.value || !next.value) {
    return;
  }

  if (next.value !== confirm.value) {
    error.value = t('password.mismatch');
    return;
  }

  busy.value = true;
  error.value = undefined;
  try {
    // 이 브라우저는 서버가 새 쿠키를 주어 로그인이 유지된다. 다른 기기는 모두 로그아웃된다.
    await session.changePassword(current.value, next.value);
    await router.replace(safeRedirect(route.query['redirect']));
  } catch (caught) {
    error.value = errorMessage(t, te, caught);
  } finally {
    busy.value = false;
  }
}
</script>

<template>
  <form class="change-password" @submit.prevent="submit">
    <h1>{{ t('password.title') }}</h1>
    <p v-if="session.state.user?.mustChangePassword" class="notice">{{ t('password.required') }}</p>
    <RioTextField
      v-model="current"
      :label="t('password.current')"
      type="password"
      name="current-password"
      autocomplete="current-password"
      required
    />
    <RioTextField
      v-model="next"
      :label="t('password.new')"
      :supporting-text="t('password.rule')"
      type="password"
      name="new-password"
      autocomplete="new-password"
      required
    />
    <RioTextField
      v-model="confirm"
      :label="t('password.confirm')"
      type="password"
      name="confirm-password"
      autocomplete="new-password"
      required
    />
    <p v-if="error" class="error" role="alert">{{ error }}</p>
    <RioButton type="submit" variant="filled" :disabled="busy">{{ t('password.submit') }}</RioButton>
    <template v-if="session.state.user?.mustChangePassword">
      <RioButton variant="text" class="logout" :disabled="loggingOut" @click="logout">{{ t('account.logout') }}</RioButton>
      <p v-if="logoutError" class="error" role="alert">{{ logoutError }}</p>
    </template>
  </form>
</template>

<style scoped>
.change-password {
  display: flex;
  flex-direction: column;
  gap: 16px;
  max-width: 360px;
  margin: 32px auto;
}

.error {
  color: var(--rio-color-error, #b3261e);
}
</style>
