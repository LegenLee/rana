import { ApiError, NetworkError } from '@rana/api-client';

type Translate = (key: string, params?: Record<string, unknown>) => string;
type HasKey = (key: string) => boolean;

/**
 * 오류를 화면 문구로 바꾼다. code와 params로 화면 언어의 locales(errors.*)에서 만들고,
 * 그 키가 없으면(서버가 더 새것이라 모르는 code) 서버가 요청 언어로 만든 detail을 쓴다.
 */
export function errorMessage(t: Translate, te: HasKey, error: unknown): string {
  if (error instanceof NetworkError) {
    return t('errors.network');
  }

  if (error instanceof ApiError) {
    const key = `errors.${error.code}`;
    if (te(key)) {
      return t(key, error.params);
    }

    if (error.detail) {
      return error.detail;
    }
  }

  return t('errors.unknown');
}
