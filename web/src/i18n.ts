import { defaultLocale, messages } from '@rana/ui';
import { createI18n } from 'vue-i18n';

export const i18n = createI18n({
  legacy: false,
  locale: defaultLocale,
  fallbackLocale: defaultLocale,
  messages,
});
