import { defineConfig, devices } from "@playwright/test";

const port = Number(process.env.PORT ?? 3100);
// Live mode against an API with no data yet: a second server from the same build, pointed at e2e/emptyApi.mjs.
const livePort = port + 1;
const emptyApiPort = port + 99;

/**
 * Smoke tests against a production build. Run `npm run build` first; `npm run test:e2e` then starts
 * `next start` twice: once in fixture mode, which most tests use, and once in live mode against a
 * stand-in API with no data (E2E_LIVE_BASE_URL), for the empty states. Set E2E_BASE_URL to test a
 * server that is already running instead; the live-mode tests then run only if E2E_LIVE_BASE_URL is set too.
 */
if (!process.env.E2E_BASE_URL) {
  process.env.E2E_LIVE_BASE_URL = `http://localhost:${livePort}`;
}

export default defineConfig({
  testDir: "./e2e",
  fullyParallel: true,
  forbidOnly: Boolean(process.env.CI),
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? "github" : "list",
  use: {
    baseURL: process.env.E2E_BASE_URL ?? `http://localhost:${port}`,
    trace: "retain-on-failure",
    // For machines with a preinstalled Chromium that does not match this Playwright release.
    launchOptions: process.env.PLAYWRIGHT_CHROMIUM_PATH ? { executablePath: process.env.PLAYWRIGHT_CHROMIUM_PATH } : {},
  },
  projects: [
    { name: "desktop", use: { ...devices["Desktop Chrome"], viewport: { width: 1440, height: 900 } } },
    { name: "phone", use: { ...devices["Pixel 7"] } },
  ],
  webServer: process.env.E2E_BASE_URL
    ? undefined
    : [
        {
          command: `npx next start -p ${port}`,
          url: `http://localhost:${port}`,
          reuseExistingServer: !process.env.CI,
          timeout: 60_000,
          env: { QUORIX_API_URL: "" },
        },
        {
          command: `node e2e/emptyApi.mjs ${emptyApiPort}`,
          url: `http://localhost:${emptyApiPort}`,
          reuseExistingServer: !process.env.CI,
          timeout: 10_000,
        },
        {
          command: `npx next start -p ${livePort}`,
          url: `http://localhost:${livePort}/sample`,
          reuseExistingServer: !process.env.CI,
          timeout: 60_000,
          env: { QUORIX_API_URL: `http://localhost:${emptyApiPort}` },
        },
      ],
});
