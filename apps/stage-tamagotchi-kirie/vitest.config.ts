import { resolve } from 'node:path'

import vue from '@vitejs/plugin-vue'
import Info from 'unplugin-info/vite'
import VueRouter from 'vue-router/vite'

import { playwright } from '@vitest/browser-playwright'
import { defineConfig } from 'vitest/config'

export default defineConfig({
  root: import.meta.dirname,
  plugins: [
    // Provides the `~build/*` virtual modules some pages pull in
    // (e.g. stage-ui's `use-build-info`).
    Info(),
    // Page tests import `.vue` pages; without this the browser run fails
    // with "Install @vitejs/plugin-vue to handle .vue files".
    vue(),
  ],
  resolve: {
    alias: {
      '@proj-airi/stage-host-context': resolve(import.meta.dirname, 'src-web/src/renderer/host-context/index.ts'),
    },
  },
  test: {
    projects: [
      {
        extends: true,
        test: {
          name: 'node',
          environment: 'jsdom',
          include: [
            'src-web/src/renderer/host-context/**/*.test.ts',
            'src-web/src/renderer/window-context.test.ts',
            'src-web/src/renderer/dahlia-host.test.ts',
            'src-web/src/renderer/stores/tools/builtin/widgets.test.ts',
            'src-web/src/renderer/stores/tools/mcp.test.ts',
            'src-web/src/renderer/utils/stage-loading.test.ts',
          ],
          exclude: ['src-web/src/renderer/host-context/**/*.browser.test.ts'],
        },
      },
      {
        extends: true,
        plugins: [
          // The pages carry a `<route>` block, and this plugin is the
          // one that turns that block into a module. A test that imports a page
          // fails to resolve it without this plugin.
          VueRouter({ dts: false, routesFolder: ['src-web/src/renderer/pages'] }),
        ],
        test: {
          name: 'browser',
          include: ['src-web/src/renderer/host-context/**/*.browser.test.ts', 'src-web/src/renderer/pages/**/*.browser.test.ts'],
          browser: {
            enabled: true,
            headless: true,
            provider: playwright(),
            instances: [
              { browser: 'chromium' },
            ],
          },
        },
      },
    ],
  },
})
