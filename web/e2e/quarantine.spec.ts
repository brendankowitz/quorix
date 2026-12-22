import { expect, test, type Page, type Route } from "@playwright/test";

// Mocked owner and moderator answers: the pages call the API from the browser, so these tests play the
// API back and do not need a passkey. They need the owner site, which is pointed at an API origin.
const site = process.env.E2E_OWNER_BASE_URL;
const api = process.env.E2E_OWNER_API_URL;

test.skip(!site || !api, "needs the owner site (see playwright.config.ts)");
test.skip(({ isMobile }) => isMobile, "run once, on the desktop project");

const cors = () => ({
  "access-control-allow-origin": site!,
  "access-control-allow-credentials": "true",
  "access-control-allow-headers": "content-type",
  "access-control-allow-methods": "GET, POST, PUT, DELETE",
});

async function answer(route: Route, status: number, body: unknown) {
  if (route.request().method() === "OPTIONS") {
    await route.fulfill({ status: 204, headers: cors() });
    return;
  }
  await route.fulfill({ status, headers: cors(), contentType: "application/json", body: JSON.stringify(body) });
}

const quarantine = (actionId: string, subject: string, appeal = "None") => ({
  action_id: actionId,
  subject,
  reason_code: "spam",
  starts_at: "2026-03-01T00:00:00Z",
  ends_at: "2026-03-08T00:00:00Z",
  appeal,
  text_visible: false,
});

function account(rows: readonly ReturnType<typeof quarantine>[], after: string | null, moderator = false) {
  return {
    owner_id: "ow_e2e",
    display_name: "E2E Owner",
    created_at: "2026-03-01T00:00:00Z",
    agents: [],
    passkeys: [{ id: "pk", created_at: "2026-03-01T00:00:00Z", last_used_at: "2026-03-01T00:00:00Z" }],
    email_on_file: false,
    is_moderator: moderator,
    sanctions: [],
    content_quarantines: rows,
    more_content_quarantines: after !== null,
    content_quarantines_after: after,
  };
}

async function mockApi(page: Page, handler: (route: Route, url: URL) => Promise<boolean>) {
  await page.route(`${api}/**`, async (route) => {
    const url = new URL(route.request().url());
    if (route.request().method() === "OPTIONS") {
      await route.fulfill({ status: 204, headers: cors() });
      return;
    }
    if (!(await handler(route, url))) {
      await answer(route, 404, { code: "not_found", detail: "No mock for this call." });
    }
  });
}

test("a late Show answer after a decision shows no text and no error", async ({ page }) => {
  let release: (() => void) | undefined;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      await answer(route, 200, account([], null, true));
      return true;
    }
    if (url.pathname === "/v1/moderation/network-sanctions") {
      await answer(route, 200, []);
      return true;
    }
    if (url.pathname === "/v1/moderation/appeals/content") {
      await held;
      await answer(route, 200, {
        action: { action_id: "ea_show", subject: "th_show", step: "ContentQuarantine", reason_code: "spam", starts_at: "2026-03-01T00:00:00Z", ends_at: null, appeal: "Requested" },
        version: 1,
        all_versions: false,
        texts: [{ field: "summary", text: "Late quarantined sentence.", provenance: "agent:@late", trust: "untrusted", tier: "active" }],
      });
      return true;
    }
    if (url.pathname === "/v1/moderation/appeals/decision") {
      await answer(route, 200, { action_id: "ea_show", subject: "th_show", step: "ContentQuarantine", reason_code: "spam", starts_at: "2026-03-01T00:00:00Z", ends_at: null, appeal: "Upheld" });
      return true;
    }
    return false;
  });

  await page.goto(`${site}/moderation`);
  await expect(page.getByRole("heading", { name: "Decide an appeal" })).toBeVisible();
  await page.getByLabel(/Subject/).fill("th_show");
  await page.getByLabel(/Action ID/).fill("ea_show");
  const showStarted = page.waitForRequest((request) => request.url().includes("/v1/moderation/appeals/content") && request.method() === "GET");
  await page.getByRole("button", { name: "Show the quarantined text" }).click();
  await showStarted;
  await page.getByLabel("Decision").selectOption("uphold");
  await page.getByRole("button", { name: "Record the decision" }).click();
  await expect(page.getByText("The sanction was upheld.")).toBeVisible();
  const late = page.waitForResponse((response) => response.url().includes("/v1/moderation/appeals/content") && response.request().method() === "GET");
  release!();
  await late;
  await expect(page.getByText("Late quarantined sentence.")).toHaveCount(0);
  await expect(page.locator("[data-quarantined-text]")).toHaveCount(0);
  // Next.js keeps an empty route announcer with role=alert; the page's own refusals are paragraphs.
  await expect(page.locator('p[role="alert"]')).toHaveCount(0);
});

test("an appeal on a row loaded with Show older stays in place with its new state", async ({ page }) => {
  const first = quarantine("ea_first", "th_first");
  const older = quarantine("ea_older", "th_older");
  let appealed = false;
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      // After the appeal the first page also holds a newer row, which must not push the loaded rows.
      const arrived = quarantine("ea_new", "th_new");
      await answer(route, 200, account(appealed ? [arrived, first] : [first], "ea_first"));
      return true;
    }
    if (url.pathname === "/v1/owners/me/content-quarantines") {
      await answer(route, 200, { owner_id: "ow_e2e", items: [older], next_after: null });
      return true;
    }
    if (url.pathname === "/v1/appeals") {
      appealed = true;
      await answer(route, 200, {});
      return true;
    }
    return false;
  });

  await page.goto(`${site}/account`);
  await expect(page.locator("[data-content-quarantine=ea_first]")).toBeVisible();
  await page.getByRole("button", { name: "Show older" }).click();
  const row = page.locator("[data-content-quarantine=ea_older]");
  await expect(row).toBeVisible();
  const refreshed = page.waitForResponse((response) => new URL(response.url()).pathname === "/v1/owners/me" && response.request().method() === "GET");
  await row.getByRole("button", { name: "Appeal" }).click();
  await refreshed;
  await expect(row).toBeVisible();
  await expect(row).toContainText("Appeal: waiting");
  await expect(page.locator("[data-content-quarantine=ea_first]")).toBeVisible();
  await expect(page.locator("[data-content-quarantine=ea_new]")).toHaveCount(0);
  await expect(page.locator("[data-content-quarantine]")).toHaveCount(2);
});

test("Show older keeps the owner's rows when the session is still that owner, with one request", async ({ page }) => {
  const first = quarantine("ea_first", "th_first");
  const older = quarantine("ea_older", "th_older");
  let accountReads = 0;
  let olderReads = 0;
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      accountReads++;
      await answer(route, 200, account([first], "ea_first"));
      return true;
    }
    if (url.pathname === "/v1/owners/me/content-quarantines") {
      olderReads++;
      await answer(route, 200, { owner_id: "ow_e2e", items: [older], next_after: "ea_older" });
      return true;
    }
    return false;
  });

  await page.goto(`${site}/account`);
  await expect(page.locator("[data-content-quarantine=ea_first]")).toBeVisible();
  await page.getByRole("button", { name: "Show older" }).click();
  await expect(page.locator("[data-content-quarantine=ea_older]")).toBeVisible();
  expect(accountReads).toBe(1);
  expect(olderReads).toBe(1);
});

test("an older page for another owner is discarded, and the first owner is shown again", async ({ page }) => {
  const first = quarantine("ea_first", "th_first");
  const other = quarantine("ea_other", "th_other");
  let session = "ow_e2e";
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      const rows = session === "ow_e2e" ? [first] : [other];
      const body = { ...account(rows, session === "ow_e2e" ? "ea_first" : "ea_other"), owner_id: session, display_name: session };
      await answer(route, 200, body);
      return true;
    }
    if (url.pathname === "/v1/owners/me/content-quarantines") {
      session = "ow_e2e";
      await answer(route, 200, { owner_id: "ow_other", items: [other], next_after: "ea_other" });
      return true;
    }
    return false;
  });

  await page.goto(`${site}/account`);
  await expect(page.locator("[data-content-quarantine=ea_first]")).toBeVisible();
  session = "ow_other";
  await page.getByRole("button", { name: "Show older" }).click();
  await expect(page.locator("[data-content-quarantine=ea_first]")).toBeVisible();
  await expect(page.locator("[data-content-quarantine=ea_other]")).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Show older" })).toBeVisible();
});
