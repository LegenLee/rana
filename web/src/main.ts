import '@fontsource/roboto/400.css';
import '@fontsource/roboto/500.css';

import { createApiClient } from '@rana/api-client';
import { createRio } from '@rio-m3e/vue';
import { createApp, watch } from 'vue';

import App from './App.vue';
import { i18n, pickLocale, setLocale } from './i18n';
import { createAppRouter } from './router';
import { createSession, sessionKey } from './session';

const session = createSession((onUnauthorized) => createApiClient({ onUnauthorized }));
void session.restore();

watch(
  () => session.state.user?.locale,
  (locale) => setLocale(pickLocale(locale, navigator.languages)),
  { immediate: true },
);

createApp(App)
  .provide(sessionKey, session)
  .use(createAppRouter(session))
  .use(i18n)
  .use(createRio({ theme: { sourceColor: '#6750a4' } }))
  .mount('#app');
