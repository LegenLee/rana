import { messages } from '@rana/ui';
import { describe, expect, it } from 'vitest';

/** 문자열 값을 모두 꺼낸다. 키 경로도 함께 (실패하면 어느 문구인지 보이게). */
function* strings(value: unknown, path: string): Generator<[string, string]> {
  if (typeof value === 'string') {
    yield [path, value];
  } else if (value && typeof value === 'object') {
    for (const [key, child] of Object.entries(value)) {
      yield* strings(child, path ? `${path}.${key}` : key);
    }
  }
}

// 공유 locales는 서버의 {name} 치환과 vue-i18n 컴파일을 둘 다 거친다. vue-i18n은 @(연결 메시지), |(복수형),
// {name}이 아닌 중괄호({'...'} 리터럴 등)를 특수하게 읽어, 예를 들어 "user@example.com"을 넣으면 화면이 깨진다.
describe('shared locales', () => {
  it.each(Object.entries(messages))('locales/%s.json uses only {name} placeholders', (_, catalog) => {
    const offending = [...strings(catalog, '')]
      .filter(([, text]) => /[@|]/.test(text) || /[{}]/.test(text.replace(/\{[A-Za-z][A-Za-z0-9]*\}/g, '')))
      .map(([path, text]) => `${path}: ${text}`);

    expect(offending).toEqual([]);
  });
});
