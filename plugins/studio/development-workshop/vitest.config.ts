import { defineConfig } from 'vitest/config';
import path from 'node:path';

const sdk = path.resolve(process.env.ACCESSRELAY_SDK_ROOT || path.resolve(import.meta.dirname, '../../../../AccessRelayStudio-Source'));

export default defineConfig({
  test: {
    environment: 'jsdom',
    include: ['tests/ui/**/*.test.tsx'],
  },
  resolve: {
    alias: {
      '@accessrelay/plugin-ui': path.join(sdk, 'src/AccessRelayStudio/DesktopUi/src/game-plugins/api.ts'),
    },
  },
});
