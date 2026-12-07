import { ref } from 'vue';
import { useI18n } from 'vue-i18n';
import { useRouter } from 'vue-router';

import { errorMessage } from './errors';
import { useSession } from './session';

/**
 * 로그아웃 버튼. 설정 화면과 비밀번호 변경 화면이 함께 쓴다.
 * 서버에 닿지 못하면 서버 세션이 살아 있을 수 있으니 로그인 상태를 유지하고 오류를 보인다.
 */
export function useLogout() {
  const { t, te } = useI18n();
  const session = useSession();
  const router = useRouter();

  const loggingOut = ref(false);
  const logoutError = ref<string>();

  async function logout() {
    loggingOut.value = true;
    logoutError.value = undefined;
    try {
      await session.logout();
      await router.replace('/login');
    } catch (caught) {
      logoutError.value = errorMessage(t, te, caught);
    } finally {
      loggingOut.value = false;
    }
  }

  return { logout, loggingOut, logoutError };
}
