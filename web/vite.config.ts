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
    // 개발 중에는 API 요청을 ASP.NET 서버로 넘긴다 (server/src/Rana.Api, http://localhost:5080)
    proxy: {
      '/api': 'http://localhost:5080',
    },
  },
});
