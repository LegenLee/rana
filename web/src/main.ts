import '@fontsource/roboto/400.css';
import '@fontsource/roboto/500.css';

import { createRio } from '@rio-m3e/vue';
import { createApp } from 'vue';

import App from './App.vue';
import { i18n } from './i18n';
import { router } from './router';

createApp(App)
  .use(router)
  .use(i18n)
  .use(createRio({ theme: { sourceColor: '#6750a4' } }))
  .mount('#app');
