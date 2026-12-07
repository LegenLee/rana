// 문구 원본은 저장소 루트의 locales/에 있다. 서버도 같은 파일을 실행 파일에 넣어 읽는다.
// 자리 표시자는 {name} 한 가지만 쓴다 (vue-i18n과 서버가 같은 문법으로 읽는 최소한).
import en from '../../../locales/en.json';
import ko from '../../../locales/ko.json';

/** 화면 문자열. 키 구조는 한국어 파일을 기준으로 삼는다. */
export type MessageSchema = typeof ko;

export const messages = { ko, en } satisfies Record<string, MessageSchema>;

export type Locale = keyof typeof messages;

export const defaultLocale: Locale = 'ko';
