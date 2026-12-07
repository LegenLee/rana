import { defaultLocale, messages, type Locale } from '@rana/ui';
import { createI18n } from 'vue-i18n';

export function createAppI18n(locale: Locale = defaultLocale) {
  return createI18n({
    legacy: false,
    locale,
    fallbackLocale: defaultLocale,
    messages,
  });
}

export const i18n = createAppI18n();

const supported = Object.keys(messages) as Locale[];

function resolve(tag: string | null | undefined): Locale | undefined {
  const language = tag?.split(/[-_]/)[0]?.toLowerCase();
  return supported.find((locale) => locale === language);
}

/** 화면 언어: 사용자가 정한 언어 → 브라우저 언어 중 지원하는 것 → 기본 언어(ko). 서버와 같은 순서다. */
export function pickLocale(userLocale: string | null | undefined, browserLanguages: readonly string[]): Locale {
  return resolve(userLocale) ?? browserLanguages.map(resolve).find((locale) => locale !== undefined) ?? defaultLocale;
}

export function setLocale(locale: Locale) {
  i18n.global.locale.value = locale;
  document.documentElement.lang = locale;
}
