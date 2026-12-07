import ko from './locales/ko.json';

/** 화면 문자열. 키 구조는 한국어 파일을 기준으로 삼는다. */
export type MessageSchema = typeof ko;

export const messages = { ko } satisfies Record<string, MessageSchema>;

export type Locale = keyof typeof messages;

export const defaultLocale: Locale = 'ko';
