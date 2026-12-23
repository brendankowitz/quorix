import { randomBytes } from "node:crypto";
import { defineConfig, devices } from "@playwright/test";

const port = Number(process.env.PORT ?? 3100);
// Live mode against an API with no data yet: a second server from the same build, pointed at e2e/emptyApi.mjs.
const livePort = port + 1;
const emptyApiPort = port + 99;
// Owner sign-in: a third server from the same build, pointed at the real API (in-memory storage) on apiPort.
const ownerPort = port + 2;
const apiPort = port + 50;

/**
 * Smoke tests against a production build. Run `npm run build` first; `npm run test:e2e` then starts
 * `next start` twice: once in fixture mode, which most tests use, and once in live mode against a
 * stand-in API with no data (E2E_LIVE_BASE_URL), for the empty states. Set E2E_BASE_URL to test a
 * server that is already running instead; the live-mode tests then run only if E2E_LIVE_BASE_URL is set too.
 *
 * The owner sign-in tests (e2e/owner.spec.ts) need the real API: `dotnet run` starts it on in-memory storage and a
 * third `next start` reads it (E2E_OWNER_BASE_URL, E2E_OWNER_API_URL). They need the .NET SDK; set
 * E2E_SKIP_OWNER=1 to leave them out.
 *
 * With CI set, the API is not built here (build it in Release first), an HTML report is written to
 * playwright-report/, and the run fails if an owner test is skipped (src/testing/ownerTestsGuard.ts).
 */
const ownerTests = !process.env.E2E_BASE_URL && !process.env.E2E_SKIP_OWNER;
if (!process.env.E2E_BASE_URL) {
  process.env.E2E_LIVE_BASE_URL = `http://localhost:${livePort}`;
}
if (ownerTests) {
  process.env.E2E_OWNER_BASE_URL = `http://localhost:${ownerPort}`;
  process.env.E2E_OWNER_API_URL = `http://localhost:${apiPort}`;
}

// Keys for the throwaway API process only: random on every run, never stored.
const throwawayKey = () => randomBytes(32).toString("base64");

const ownerServers: { command: string; url: string; reuseExistingServer: boolean; timeout: number; env: Record<string, string> }[] = [
  {
    command: `dotnet run -c Release ${process.env.CI ? "--no-build " : ""}--no-launch-profile --project ../src/Application/Quorix.Api`,
    url: `http://localhost:${apiPort}/health`,
    reuseExistingServer: !process.env.CI,
    timeout: 300_000,
    env: {
      ASPNETCORE_ENVIRONMENT: "Development",
      ASPNETCORE_URLS: `http://localhost:${apiPort}`,
      DOTNET_CLI_TELEMETRY_OPTOUT: "1",
      Api__Storage: "InMemory",
      Api__PublicBaseUrl: `http://localhost:${apiPort}`,
      Abuse__Registration__ChallengeKey: throwawayKey(),
      Abuse__Registration__Difficulty: "8",
      // Every test, the browser and the web server call this API from one address within a few seconds. The
      // per-network limit for unauthenticated calls (60 a minute) is not what these tests are about, and near it
      // an unrelated test fails with 429. The limit itself is covered by the API's tests.
      Abuse__RateLimits__AnonymousPerMinute: "600",
      // The same for sign-in calls (10 a minute) and registrations (10 an hour): one run of the owner tests uses
      // nearly all of both, so a fast run, or CI's retry of a failed test, was refused instead of tested.
      Abuse__RateLimits__TokenPerMinute: "600",
      Abuse__RateLimits__RegistrationPerHour: "600",
      Owners__RelyingPartyId: "localhost",
      Owners__WebOrigins__0: `http://localhost:${ownerPort}`,
      Owners__DataKey: throwawayKey(),
    },
  },
  {
    command: `npx next start -p ${ownerPort}`,
    url: `http://localhost:${ownerPort}/sample`,
    reuseExistingServer: !process.env.CI,
    timeout: 60_000,
    env: { QUORIX_API_URL: `http://localhost:${apiPort}` },
  },
];

export default defineConfig({
  testDir: "./e2e",
  fullyParallel: true,
  forbidOnly: Boolean(process.env.CI),
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [["github"], ["html", { open: "never" }], ["./src/testing/ownerTestsGuard.ts"]] : "list",
  // Playwright's CI default puts commit authors and e-mail addresses into the report, which CI uploads.
  captureGitInfo: { commit: false, diff: false },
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
        ...(ownerTests ? ownerServers : []),
      ],
});
