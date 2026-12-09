import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const repoRoot = fileURLToPath(new URL('../../', import.meta.url));

/** E2E용 서버의 DB와 데이터 폴더. 실행할 때마다 비운다 (playwright.config.ts). */
export const runDirectory = path.join(repoRoot, 'e2e', '.run');

/** 개발 중에 띄워 둔 서버(5080)와 겹치지 않는 포트 */
export const apiPort = 5180;
/** 개발 중에 띄워 둔 웹(5173)과 겹치지 않는 포트 */
export const webPort = 5273;

/** API 서버와 create-admin 명령이 함께 쓰는 설정. 둘이 같은 DB를 본다. */
export const serverEnv: Record<string, string> = {
  ASPNETCORE_URLS: `http://localhost:${apiPort}`,
  Database__Provider: 'sqlite',
  ConnectionStrings__Rana: `Data Source=${path.join(runDirectory, 'rana.db')}`,
  Rana__DataDirectory: path.join(runDirectory, 'data'),
  // create-admin의 출력을 영어로 받아 일회용 비밀번호를 읽는다.
  Rana__DefaultLocale: 'en',
  // 빌드가 남긴 MSBuild 작업 프로세스가 출력을 붙잡아 끝나지 않는 일을 막는다.
  MSBUILDDISABLENODEREUSE: '1',
  DOTNET_CLI_USE_MSBUILD_SERVER: '0',
};

/** 화면 문구. 테스트도 화면과 같은 파일에서 읽어, 문구를 고쳐도 따라간다. */
export const en = JSON.parse(readFileSync(path.join(repoRoot, 'locales', 'en.json'), 'utf8')) as typeof import('../../locales/en.json');
