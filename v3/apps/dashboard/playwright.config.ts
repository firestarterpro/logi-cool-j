import { defineConfig } from '@playwright/test';

// Opt-in smoke test: `npm run build` the Dashboard and `dotnet build` the host first, then `npm run test:smoke`.
// It starts the host headless in simulator mode with a throwaway data root (tests/start-host.mjs). Not part of dotnet test.
// Uses the installed Microsoft Edge (channel msedge) so no browser download is needed; set PW_CHANNEL to override.
const port = process.env.LOGICOOLJ_TEST_PORT ?? '5898';
export default defineConfig({
  testDir: './tests',
  testMatch: /.*\.spec\.ts/,
  timeout: 60_000,
  workers: 1,
  reporter: [['list']],
  use: {
    baseURL: `http://127.0.0.1:${port}`,
    channel: process.env.PW_CHANNEL ?? 'msedge',
    headless: true,
    trace: 'retain-on-failure',
  },
  webServer: {
    command: 'node tests/start-host.mjs',
    url: `http://127.0.0.1:${port}/index.html`,
    reuseExistingServer: false,
    timeout: 60_000,
    gracefulShutdown: { signal: 'SIGTERM', timeout: 5000 },
  },
});
