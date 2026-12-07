/// <reference types="vitest/config" />
import vue from '@vitejs/plugin-vue';
import { defineConfig } from 'vite';

export default defineConfig({
  plugins: [vue()],
  define: {
    // vue-i18n 빌드 플래그 (Composition API만 쓴다)
    __VUE_I18N_FULL_INSTALL__: true,
    __VUE_I18N_LEGACY_API__: false,
    __INTLIFY_PROD_DEVTOOLS__: false,
  },
  server: {
    // 개발 중에는 API 요청을 ASP.NET 서버로 넘긴다 (server/src/Rana.Api, http://localhost:5080).
    // E2E 테스트는 개발 서버와 겹치지 않게 다른 포트의 서버를 RANA_API_URL로 준다.
    proxy: {
      '/api': process.env['RANA_API_URL'] ?? 'http://localhost:5080',
    },
  },
  test: {
    environment: 'happy-dom',
    include: ['src/**/*.test.ts'],
    // Rio는 컴포넌트에서 CSS 파일을 바로 불러온다. Node가 직접 읽지 못하므로 Vite가 변환하게 한다.
    server: { deps: { inline: [/@rio-m3e\//] } },
    // Rio의 물결 효과는 애니메이션을 취소한다. 표준(Web Animations)은 그때 거부되는 finished를 처리된 것으로 두지만
    // happy-dom은 그러지 않아 처리되지 않은 거부로 보고된다. 브라우저에서는 생기지 않으니 이것만 거른다.
    onUnhandledError: (error) => !(error.name === 'AbortError' && error.message === 'The animation was canceled.'),
  },
});
