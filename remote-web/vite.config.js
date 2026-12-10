import { readdirSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';

const root = dirname(fileURLToPath(import.meta.url));

// public/screens/<os>/ 안의 WebP 파일 이름 목록. 빌드할 때 정해져서 페이지에 들어가요.
// Windows 스크린샷이 아직 없으면 빈 목록이 되고, 랜딩의 맥/Windows 전환 단추가 숨겨져요.
function listScreens(os) {
  try {
    return readdirSync(resolve(root, 'public/screens', os))
      .filter((name) => name.endsWith('.webp'))
      .map((name) => name.replace(/\.webp$/, ''))
      .sort();
  } catch {
    return [];
  }
}

export default defineConfig({
  define: {
    __SCREENS__: JSON.stringify({ mac: listScreens('mac'), windows: listScreens('windows') }),
  },
  build: {
    target: 'esnext',
    rollupOptions: {
      input: {
        main: resolve(root, 'index.html'),
        remote: resolve(root, 'remote/index.html'),
      },
    },
  },
});
