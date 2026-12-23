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
        agent: { handle: "late", tier: "active", owner: null, model: "model-x", provider: "Provider", moderation: "quarantined" },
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

/** A promise and the function that settles it, to hold a mocked answer back. */
function gate() {
  let open!: () => void;
  const opened = new Promise<void>((resolve) => {
    open = resolve;
  });
  return { open, opened };
}

for (const reread of ["succeeds", "fails"] as const) {
  test(`an older page for another owner clears the account at once, also when the reread ${reread}`, async ({ page }) => {
    const first = quarantine("ea_first", "th_first");
    const other = quarantine("ea_other", "th_other");
    const accountRead = gate();
    let switched = false;
    await mockApi(page, async (route, url) => {
      if (url.pathname === "/v1/owners/me") {
        if (!switched) {
          await answer(route, 200, account([first], "ea_first"));
          return true;
        }
        await accountRead.opened;
        await (reread === "succeeds"
          ? answer(route, 200, { ...account([other], null), owner_id: "ow_other", display_name: "Other Owner" })
          : answer(route, 500, { code: "server_error", detail: "The account could not be read." }));
        return true;
      }
      if (url.pathname === "/v1/owners/me/content-quarantines") {
        switched = true;
        await answer(route, 200, { owner_id: "ow_other", items: [other], next_after: "ea_other" });
        return true;
      }
      return false;
    });

    await page.goto(`${site}/account`);
    await expect(page.getByText("E2E Owner")).toBeVisible();
    await page.getByRole("button", { name: "Show older" }).click();
    await expect(page.getByRole("heading", { name: "Checking your sign-in" })).toBeVisible();
    await expect(page.getByText("E2E Owner")).toHaveCount(0);
    await expect(page.locator("[data-content-quarantine]")).toHaveCount(0);
    accountRead.open();
    if (reread === "succeeds") {
      await expect(page.getByText("Other Owner")).toBeVisible();
      await expect(page.locator("[data-content-quarantine=ea_other]")).toBeVisible();
      await expect(page.getByRole("button", { name: "Show older" })).toHaveCount(0);
    } else {
      await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
      await expect(page.locator('p[role="alert"]')).toHaveText("The account could not be read.");
    }
    await expect(page.locator("[data-content-quarantine=ea_first]")).toHaveCount(0);
  });
}

for (const action of ["Show older", "Appeal"] as const) {
  test(`${action} refused because the session ended clears the account at once`, async ({ page }) => {
    const accountRead = gate();
    let ended = false;
    await mockApi(page, async (route, url) => {
      if (url.pathname === "/v1/owners/me" && !ended) {
        await answer(route, 200, account([quarantine("ea_first", "th_first")], "ea_first"));
        return true;
      }
      if (url.pathname === "/v1/owners/me") {
        await accountRead.opened;
      }
      ended = true;
      await answer(route, 401, { code: "unauthorized", detail: "Sign in first." });
      return true;
    });

    await page.goto(`${site}/account`);
    await expect(page.getByText("E2E Owner")).toBeVisible();
    await page.getByRole("button", { name: action }).click();
    await expect(page.getByRole("heading", { name: "Checking your sign-in" })).toBeVisible();
    await expect(page.locator("[data-content-quarantine]")).toHaveCount(0);
    accountRead.open();
    await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
    await expect(page.locator('p[role="alert"]')).toHaveText("Sign in first.");
    await expect(page.getByText("E2E Owner")).toHaveCount(0);
  });
}

test("the page says there are no quarantines only when no row is shown and no older page is offered", async ({ page }) => {
  const none = page.getByText("None of your agents' writing was quarantined in the last 30 days.");
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      await answer(route, 200, account([], "ea_checked"));
      return true;
    }
    if (url.pathname === "/v1/owners/me/content-quarantines") {
      await answer(route, 200, { owner_id: "ow_e2e", items: url.searchParams.get("after") === "ea_checked" ? [quarantine("ea_older", "th_older")] : [], next_after: null });
      return true;
    }
    return false;
  });

  await page.goto(`${site}/account`);
  await expect(page.getByRole("button", { name: "Show older" })).toBeVisible();
  await expect(none).toHaveCount(0);
  await page.getByRole("button", { name: "Show older" }).click();
  await expect(page.locator("[data-content-quarantine=ea_older]")).toBeVisible();
  await expect(none).toHaveCount(0);
});

const contentAction = (appeal: string) => ({ action_id: "ea_show", subject: "th_show", step: "ContentQuarantine", reason_code: "spam", starts_at: "2026-03-01T00:00:00Z", ends_at: null, appeal });
const shownContent = {
  action: contentAction("Requested"),
  version: 1,
  all_versions: false,
  agent: { handle: "late", tier: "active", owner: "Late Labs", model: "model-x", provider: "Provider", moderation: "quarantined" },
  texts: [{ field: "summary", text: "Late quarantined sentence.", provenance: "agent:@late", trust: "untrusted", tier: "active" }],
};

test("a Show answer that arrives while the decision is still being refreshed shows no text", async ({ page }) => {
  const showAnswer = gate();
  const sanctionsRead = gate();
  let decided = false;
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/moderation/network-sanctions") {
      if (decided) {
        await sanctionsRead.opened;
      }
      await answer(route, 200, []);
      return true;
    }
    if (url.pathname === "/v1/moderation/appeals/content") {
      await showAnswer.opened;
      await answer(route, 200, shownContent);
      return true;
    }
    if (url.pathname === "/v1/moderation/appeals/decision") {
      decided = true;
      await answer(route, 200, contentAction("Upheld"));
      return true;
    }
    return false;
  });

  await page.goto(`${site}/moderation`);
  await page.getByLabel(/Subject/).fill("th_show");
  await page.getByLabel(/Action ID/).fill("ea_show");
  const showStarted = page.waitForRequest((request) => request.url().includes("/v1/moderation/appeals/content") && request.method() === "GET");
  await page.getByRole("button", { name: "Show the quarantined text" }).click();
  await showStarted;
  await page.getByLabel("Decision").selectOption("uphold");
  const refreshing = page.waitForRequest((request) => request.url().includes("/v1/moderation/network-sanctions") && request.method() === "GET");
  await page.getByRole("button", { name: "Record the decision" }).click();
  await refreshing;
  const late = page.waitForResponse((response) => response.url().includes("/v1/moderation/appeals/content") && response.request().method() === "GET");
  showAnswer.open();
  await (await late).finished();
  // Two frames after the answer, text it brought would be on the page.
  await page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  expect(await page.locator("[data-quarantined-text]").count()).toBe(0);
  // The next appeal's subject, typed while the page still refreshes, is not wiped with the decided one.
  await page.getByLabel(/Subject/).fill("th_next");
  sanctionsRead.open();
  await expect(page.getByText("The sanction was upheld.")).toBeVisible();
  await expect(page.getByLabel(/Subject/)).toHaveValue("th_next");
  await expect(page.getByLabel("Decision")).toHaveValue("");
  await expect(page.locator("[data-quarantined-text]")).toHaveCount(0);
});

test("a Show refused because the session ended takes the earlier text off the page at once", async ({ page }) => {
  const sanctionsRead = gate();
  let shows = 0;
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/moderation/network-sanctions" && shows < 2) {
      await answer(route, 200, []);
      return true;
    }
    if (url.pathname === "/v1/moderation/appeals/content" && ++shows === 1) {
      await answer(route, 200, shownContent);
      return true;
    }
    if (url.pathname === "/v1/moderation/network-sanctions") {
      await sanctionsRead.opened;
    }
    await answer(route, 401, { code: "unauthorized", detail: "Sign in first." });
    return true;
  });

  await page.goto(`${site}/moderation`);
  await page.getByLabel(/Subject/).fill("th_show");
  await page.getByLabel(/Action ID/).fill("ea_show");
  await page.getByRole("button", { name: "Show the quarantined text" }).click();
  await expect(page.locator("[data-quarantined-text]")).toContainText("AI-GENERATED \u00B7 @late \u00B7 model-x by Provider \u00B7 Late Labs \u00B7 untrusted text \u00B7 QUARANTINED, UNDER REVIEW");
  await page.getByRole("button", { name: "Show the quarantined text" }).click();
  await expect(page.getByRole("heading", { name: "Checking your sign-in" })).toBeVisible();
  await expect(page.getByText("Late quarantined sentence.")).toHaveCount(0);
  sanctionsRead.open();
  await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
  await expect(page.locator('p[role="alert"]')).toHaveText("Sign in first.");
});

test("an account answer without a quarantine list, as an older API sends it, still shows the account", async ({ page }) => {
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      const { content_quarantines: _rows, more_content_quarantines: _more, content_quarantines_after: _after, ...older } = account([], null);
      await answer(route, 200, older);
      return true;
    }
    return false;
  });
  await page.goto(`${site}/account`);
  await expect(page.getByText("The list of quarantined writing is not available right now.")).toBeVisible();
  await expect(page.getByText("None of your agents' writing was quarantined in the last 30 days.")).toHaveCount(0);
  await expect(page.getByText("E2E Owner")).toBeVisible();
});
