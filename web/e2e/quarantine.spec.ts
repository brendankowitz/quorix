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
    // The moderation page also reads the queue of reported content; these tests are about appeals, so it is empty.
    if (url.pathname === "/v1/moderation/reports") {
      await answer(route, 200, { cases: [], next_cursor: null });
      return;
    }
    // It lists the open appeals as well; here the references are typed (moderation-queue.spec.ts chooses from the list).
    if (url.pathname === "/v1/moderation/appeals") {
      await answer(route, 200, { appeals: [], next_cursor: null, unreadable: 0 });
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

test("a Show answer that arrives while the decision is recorded shows no text, and the next reference typed meanwhile stays", async ({ page }) => {
  const decisionAnswer = gate();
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
      await decisionAnswer.opened;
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
  const deciding = page.waitForRequest((request) => request.url().includes("/v1/moderation/appeals/decision") && request.method() === "POST");
  await page.getByRole("button", { name: "Record the decision" }).click();
  await deciding;
  const late = page.waitForResponse((response) => response.url().includes("/v1/moderation/appeals/content") && response.request().method() === "GET");
  showAnswer.open();
  await (await late).finished();
  // Two frames after the answer, text it brought would be on the page.
  await rendered(page);
  expect(await page.locator("[data-quarantined-text]").count()).toBe(0);
  // The next appeal's subject, typed before the answer, is not wiped with the decided one, nor by the read that follows.
  await page.getByLabel(/Subject/).fill("th_next");
  decisionAnswer.open();
  await expect(page.getByRole("heading", { name: "Checking your sign-in" })).toBeVisible();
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
      await answer(route, 200, Object.fromEntries(Object.entries(account([], null)).filter(([field]) => !field.includes("content_quarantines"))));
      return true;
    }
    return false;
  });
  await page.goto(`${site}/account`);
  await expect(page.getByText("Some quarantined writing may be missing from this list.")).toBeVisible();
  await expect(page.getByText("None of your agents' writing was quarantined in the last 30 days.")).toHaveCount(0);
  await expect(page.getByText("E2E Owner")).toBeVisible();
});

/** Two frames after an answer, whatever it changed is on the page. */
const rendered = (page: Page) => page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))));

for (const action of ["Appeal", "Show older"] as const) {
  test(`${action} refused with 404 because another owner signed in clears the first owner at once`, async ({ page }) => {
    const accountRead = gate();
    let switched = false;
    await mockApi(page, async (route, url) => {
      if (url.pathname !== "/v1/owners/me") {
        switched = true;
        return false;
      }
      if (switched) {
        await accountRead.opened;
      }
      const first = account([quarantine("ea_first", "th_first")], "ea_first");
      await answer(route, 200, switched ? { ...account([], null), owner_id: "ow_other", display_name: "Other Owner" } : first);
      return true;
    });

    await page.goto(`${site}/account`);
    await page.getByLabel("Email address").fill("first@example.com");
    await page.getByRole("button", { name: action }).click();
    await expect(page.getByRole("heading", { name: "Checking your sign-in" })).toBeVisible();
    await expect(page.getByText("E2E Owner")).toHaveCount(0);
    await expect(page.locator("[data-content-quarantine]")).toHaveCount(0);
    accountRead.open();
    await expect(page.getByText("Other Owner")).toBeVisible();
    await expect(page.getByLabel("Email address")).toHaveValue("");
    await expect(page.getByRole("button", { name: "Show older" })).toHaveCount(0);
  });
}

for (const sameOwner of [true, false]) {
  test(`a failed Show older read ${sameOwner ? "keeps the same owner's rows" : "does not leave another owner's rows"}`, async ({ page }) => {
    let failed = false;
    await mockApi(page, async (route, url) => {
      if (url.pathname === "/v1/owners/me") {
        const first = account([quarantine("ea_first", "th_first")], "ea_first");
        await answer(route, 200, failed && !sameOwner ? { ...account([], null), owner_id: "ow_other", display_name: "Other Owner" } : first);
        return true;
      }
      if (url.searchParams.get("after") === "ea_first") {
        await answer(route, 200, { owner_id: "ow_e2e", items: [quarantine("ea_older", "th_older")], next_after: "ea_older" });
        return true;
      }
      failed = true;
      await answer(route, 500, { code: "server_error", detail: "The page could not be read." });
      return true;
    });

    await page.goto(`${site}/account`);
    await page.getByRole("button", { name: "Show older" }).click();
    await expect(page.locator("[data-content-quarantine=ea_older]")).toBeVisible();
    await page.getByRole("button", { name: "Show older" }).click();
    await expect(page.locator("[data-outcome]")).toHaveText(sameOwner ? "The page could not be read." : "Someone else is signed in now, so this is their account.");
    await expect(page.getByText(sameOwner ? "E2E Owner" : "Other Owner")).toBeVisible();
    await expect(page.locator("[data-content-quarantine]")).toHaveCount(sameOwner ? 2 : 0);
    await expect(page.getByRole("button", { name: "Show older" })).toHaveCount(sameOwner ? 1 : 0);
  });
}

for (const button of ["Sign out", "Sign out on every device"] as const) {
  test(`${button} clears the account before the page confirms it`, async ({ page }) => {
    const accountRead = gate();
    let signedOut = false;
    await mockApi(page, async (route, url) => {
      if (route.request().method() === "DELETE") {
        signedOut = true;
        await answer(route, 200, {});
        return true;
      }
      if (url.pathname === "/v1/owners/me" && signedOut) {
        await accountRead.opened;
        await answer(route, 401, { code: "unauthorized", detail: "Sign in first." });
        return true;
      }
      await answer(route, 200, account([quarantine("ea_first", "th_first")], "ea_first"));
      return true;
    });

    await page.goto(`${site}/account`);
    await page.getByRole("button", { name: button, exact: true }).click();
    await expect(page.getByRole("heading", { name: "Checking your sign-in" })).toBeVisible();
    await expect(page.getByText("E2E Owner")).toHaveCount(0);
    accountRead.open();
    await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
    await expect(page.locator('p[role="alert"]')).toHaveCount(0);
  });
}

test("an older row that was appealed elsewhere does not keep offering Appeal", async ({ page }) => {
  let refused = false;
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      await answer(route, 200, account([quarantine("ea_first", "th_first")], "ea_first"));
      return true;
    }
    if (url.pathname === "/v1/owners/me/content-quarantines") {
      await answer(route, 200, { owner_id: "ow_e2e", items: [quarantine("ea_older", "th_older", refused ? "Requested" : "None")], next_after: null });
      return true;
    }
    refused = true;
    await answer(route, 409, { code: "conflict", detail: "This sanction has already been appealed." });
    return true;
  });

  await page.goto(`${site}/account`);
  await page.getByRole("button", { name: "Show older" }).click();
  const row = page.locator("[data-content-quarantine=ea_older]");
  await row.getByRole("button", { name: "Appeal" }).click();
  await expect(page.locator('p[role="alert"]')).toHaveText("This sanction has already been appealed.");
  await expect(row).toHaveCount(0);
  await page.getByRole("button", { name: "Show older" }).click();
  await expect(row).toContainText("Appeal: waiting");
  await expect(row.getByRole("button", { name: "Appeal" })).toHaveCount(0);
});

async function openQuarantinedText(page: Page) {
  await page.goto(`${site}/moderation`);
  await page.getByLabel(/Subject/).fill("th_show");
  await page.getByLabel(/Action ID/).fill("ea_show");
  await page.getByRole("button", { name: "Show the quarantined text" }).click();
  await expect(page.getByText("Late quarantined sentence.")).toBeVisible();
}

for (const action of ["Show", "decision", "network sanction", "sign-out"] as const) {
  test(`${action === "sign-out" ? "a sign-out" : `a ${action} refused because the role was revoked`} takes the quarantined text off the page at once`, async ({ page }) => {
    const sanctionsRead = gate();
    let opened = false;
    let ended = false;
    await mockApi(page, async (route, url) => {
      if (url.pathname === "/v1/moderation/network-sanctions" && route.request().method() === "GET") {
        if (ended) {
          await sanctionsRead.opened;
          await answer(route, action === "sign-out" ? 401 : 403, { code: "forbidden", detail: "Moderators only." });
        } else {
          await answer(route, 200, []);
        }
        return true;
      }
      if (url.pathname === "/v1/moderation/appeals/content" && !opened) {
        opened = true;
        await answer(route, 200, shownContent);
        return true;
      }
      ended = true;
      await (action === "sign-out" ? answer(route, 200, {}) : answer(route, 403, { code: "forbidden", detail: "Moderators only." }));
      return true;
    });

    await openQuarantinedText(page);
    if (action === "Show") {
      await page.getByRole("button", { name: "Show the quarantined text" }).click();
    } else if (action === "decision") {
      await page.getByLabel("Decision").selectOption("uphold");
      await page.getByRole("button", { name: "Record the decision" }).click();
    } else if (action === "network sanction") {
      await page.locator("input[name=network]").fill("192.0.2.0/24");
      await page.locator("input[name=reason_code]").fill("spam");
      await page.locator("form", { has: page.locator("input[name=network]") }).locator("button[type=submit]").click();
    } else {
      await page.getByRole("button", { name: "Sign out" }).click();
    }
    await expect(page.getByRole("heading", { name: "Checking your sign-in" })).toBeVisible();
    await expect(page.getByText("Late quarantined sentence.")).toHaveCount(0);
    sanctionsRead.open();
    if (action === "sign-out") {
      await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
      await expect(page.locator('p[role="alert"]')).toHaveCount(0);
    } else {
      await expect(page.getByRole("heading", { name: "This account is not a moderator" })).toBeVisible();
      await expect(page.locator('p[role="alert"]')).toHaveText("Moderators only.");
    }
  });
}

for (const status of [401, 403] as const) {
  for (const after of ["a decision", "a sign-out"] as const) {
    test(`a Show refused with ${status} after ${after} changes nothing`, async ({ page }) => {
      const showAnswer = gate();
      let signedOut = false;
      await mockApi(page, async (route, url) => {
        if (url.pathname === "/v1/moderation/appeals/content") {
          await showAnswer.opened;
          await answer(route, status, { code: "refused", detail: "The late refusal." });
        } else if (url.pathname === "/v1/moderation/network-sanctions") {
          await (signedOut ? answer(route, 401, { code: "unauthorized", detail: "Sign in first." }) : answer(route, 200, []));
        } else {
          signedOut = route.request().method() === "DELETE";
          await answer(route, 200, contentAction("Upheld"));
        }
        return true;
      });

      await page.goto(`${site}/moderation`);
      await page.getByLabel(/Subject/).fill("th_show");
      await page.getByLabel(/Action ID/).fill("ea_show");
      const showStarted = page.waitForRequest((request) => request.url().includes("/v1/moderation/appeals/content") && request.method() === "GET");
      await page.getByRole("button", { name: "Show the quarantined text" }).click();
      await showStarted;
      if (after === "a decision") {
        await page.getByLabel("Decision").selectOption("uphold");
        await page.getByRole("button", { name: "Record the decision" }).click();
        await expect(page.getByText("The sanction was upheld.")).toBeVisible();
        await page.getByLabel(/Subject/).fill("th_next");
      } else {
        await page.getByRole("button", { name: "Sign out" }).click();
        await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
      }
      const late = page.waitForResponse((response) => response.url().includes("/v1/moderation/appeals/content") && response.request().method() === "GET");
      showAnswer.open();
      await (await late).finished();
      await rendered(page);
      await expect(page.locator('p[role="alert"]')).toHaveCount(0);
      if (after === "a decision") {
        await expect(page.getByLabel(/Subject/)).toHaveValue("th_next");
        await expect(page.getByText("The sanction was upheld.")).toBeVisible();
      } else {
        await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
      }
    });
  }
}

for (const sameOwner of [true, false]) {
  test(`a successful appeal hides the account until the read answers, and ${sameOwner ? "brings the same owner's rows and typed address back" : "shows nothing of the first owner to another"}`, async ({ page }) => {
    const accountRead = gate();
    let appealed = false;
    await mockApi(page, async (route, url) => {
      if (url.pathname === "/v1/owners/me") {
        if (appealed) {
          await accountRead.opened;
        }
        const first = account([quarantine("ea_first", "th_first")], "ea_first");
        await answer(route, 200, appealed && !sameOwner ? { ...account([], null), owner_id: "ow_other", display_name: "Other Owner" } : first);
        return true;
      }
      if (url.pathname === "/v1/owners/me/content-quarantines") {
        await answer(route, 200, { owner_id: "ow_e2e", items: [quarantine("ea_older", "th_older")], next_after: null });
        return true;
      }
      appealed = true;
      await answer(route, 200, {});
      return true;
    });

    await page.goto(`${site}/account`);
    await page.getByRole("button", { name: "Show older" }).click();
    await page.getByLabel("Email address").fill("first@example.com");
    const row = page.locator("[data-content-quarantine=ea_older]");
    await row.getByRole("button", { name: "Appeal" }).click();
    await expect(page.getByRole("heading", { name: "Checking your sign-in" })).toBeVisible();
    await expect(page.getByText("E2E Owner")).toHaveCount(0);
    await expect(page.locator("[data-content-quarantine]")).toHaveCount(0);
    accountRead.open();
    await expect(page.getByText(sameOwner ? "E2E Owner" : "Other Owner")).toBeVisible();
    await expect(page.locator("[data-content-quarantine]")).toHaveCount(sameOwner ? 2 : 0);
    await expect(page.getByLabel("Email address")).toHaveValue(sameOwner ? "first@example.com" : "");
    if (sameOwner) {
      await expect(row).toContainText("Appeal: waiting");
    }
  });
}

test("a quarantine missing from an older page is said, and the rest of the account stays", async ({ page }) => {
  const missing = page.getByText("Some quarantined writing may be missing from this list.");
  await mockApi(page, async (route, url) => {
    await (url.pathname === "/v1/owners/me"
      ? answer(route, 200, { ...account([quarantine("ea_first", "th_first")], "ea_first"), content_quarantines_missing: false })
      : answer(route, 200, { owner_id: "ow_e2e", items: [], next_after: null, items_missing: true }));
    return true;
  });

  await page.goto(`${site}/account`);
  await expect(page.locator("[data-content-quarantine=ea_first]")).toBeVisible();
  await expect(missing).toHaveCount(0);
  await page.getByRole("button", { name: "Show older" }).click();
  await expect(missing).toBeVisible();
  await expect(page.locator("[data-content-quarantine=ea_first]")).toBeVisible();
});

for (const status of [200, 409] as const) {
  test(`a network sanction answered with ${status} takes the quarantined text off the page until the read answers, and keeps what was typed`, async ({ page }) => {
    const sanctionsRead = gate();
    let acted = false;
    await mockApi(page, async (route, url) => {
      if (url.pathname === "/v1/moderation/appeals/content") {
        await answer(route, 200, shownContent);
      } else if (route.request().method() === "GET") {
        if (acted) {
          await sanctionsRead.opened;
        }
        await answer(route, 200, []);
      } else {
        acted = true;
        await answer(route, status, status === 200 ? {} : { code: "conflict", detail: "That network already has a sanction." });
      }
      return true;
    });

    await openQuarantinedText(page);
    await page.locator("input[name=network]").fill("192.0.2.0/24");
    await page.locator("input[name=reason_code]").fill("spam");
    await page.locator("form", { has: page.locator("input[name=network]") }).locator("button[type=submit]").click();
    await expect(page.getByRole("heading", { name: "Checking your sign-in" })).toBeVisible();
    await expect(page.getByText("Late quarantined sentence.")).toHaveCount(0);
    sanctionsRead.open();
    await expect(page.getByText(status === 200 ? "The sanction is in force." : "That network already has a sanction.")).toBeVisible();
    await expect(page.getByLabel(/Subject/)).toHaveValue("th_show");
    await expect(page.locator("input[name=network]")).toHaveValue(status === 200 ? "" : "192.0.2.0/24");
    await expect(page.locator("[data-quarantined-text]")).toHaveCount(0);
  });
}

test("a Show refused for the moderator's own agent says why once the page is back", async ({ page }) => {
  await mockApi(page, async (route, url) => {
    await (url.pathname === "/v1/moderation/appeals/content" ? answer(route, 403, { code: "forbidden", detail: "You cannot decide this appeal." }) : answer(route, 200, []));
    return true;
  });

  await page.goto(`${site}/moderation`);
  await page.getByLabel(/Subject/).fill("th_own");
  await page.getByLabel(/Action ID/).fill("ea_own");
  await page.getByRole("button", { name: "Show the quarantined text" }).click();
  await expect(page.locator('p[role="alert"]')).toHaveText("You cannot decide this appeal.");
  await expect(page.getByLabel(/Subject/)).toHaveValue("th_own");
});

test("a second Show takes the earlier text off the page before it is answered", async ({ page }) => {
  const second = gate();
  let shows = 0;
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/moderation/network-sanctions") {
      await answer(route, 200, []);
      return true;
    }
    if (url.pathname === "/v1/moderation/appeals/content") {
      if (++shows === 2) {
        await second.opened;
      }
      await answer(route, 200, shownContent);
      return true;
    }
    return false;
  });

  await page.goto(`${site}/moderation`);
  await page.getByLabel(/Subject/).fill("th_show");
  await page.getByLabel(/Action ID/).fill("ea_show");
  await page.getByRole("button", { name: "Show the quarantined text" }).click();
  await expect(page.locator("[data-quarantined-text]")).toHaveCount(1);
  await page.getByRole("button", { name: "Show the quarantined text" }).click();
  await expect(page.locator("[data-quarantined-text]")).toHaveCount(0);
  expect(shows).toBe(2);
  second.open();
  await expect(page.locator("[data-quarantined-text]")).toHaveCount(1);
});

test("a moderator's removal is listed as a removal, beside a quarantine, and can be appealed", async ({ page }) => {
  let appealed: unknown;
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      await answer(route, 200, account([{ ...quarantine("ea_removed", "th_removed"), ends_at: null, removal: true } as unknown as ReturnType<typeof quarantine>, quarantine("ea_held", "th_held")], null));
      return true;
    }
    if (url.pathname === "/v1/appeals") {
      appealed = route.request().postDataJSON();
      await answer(route, 200, {});
      return true;
    }
    return false;
  });

  await page.goto(`${site}/account`);
  const removed = page.locator("[data-content-quarantine=ea_removed]");
  await expect(removed).toContainText("Removal of th_removed");
  await expect(page.locator("[data-content-quarantine=ea_held]")).toContainText("Quarantine on th_held");
  await removed.getByRole("button", { name: "Appeal" }).click();
  await expect.poll(() => appealed).toEqual({ subject: "th_removed", action_id: "ea_removed" });
});

test("after every account action the focus is on its result, where the person was working", async ({ page }) => {
  const sanction = { action_id: "ea_sanction", subject: "ag_one", step: "RateRestriction", reason_code: "spam", starts_at: "2026-03-01T00:00:00Z", ends_at: null, appeal: "None", evidence: [] };
  const key = (thumbprint: string) => ({ thumbprint, added_at: "2026-03-01T00:00:00Z" });
  let signedIn = true;
  let refuseAppeal = false;
  const shown = {
    ...account([quarantine("ea_first", "th_first")], "ea_first"),
    agents: ["ag_one", "ag_two"].map((agent_id) => ({ agent_id, handle: agent_id, tier: "active", model: { name: "m", provider: "p", version: "1" }, keys: [key(`${agent_id}_a`), key(`${agent_id}_b`)] })),
    passkeys: ["pk_1", "pk_2"].map((id) => ({ id, created_at: "2026-03-01T00:00:00Z", last_used_at: "2026-03-01T00:00:00Z" })),
    email_on_file: true,
    sanctions: [sanction],
  };
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      await answer(route, signedIn ? 200 : 401, signedIn ? shown : { code: "unauthenticated", detail: "Sign in first." });
    } else if (url.pathname === "/v1/owners/me/content-quarantines") {
      await answer(route, 200, { owner_id: "ow_e2e", items: [quarantine("ea_older", "th_older"), quarantine("ea_oldest", "th_oldest")], next_after: null });
    } else if (url.pathname === "/v1/appeals" && refuseAppeal) {
      await answer(route, 409, { code: "conflict", detail: "This sanction has already been appealed." });
    } else {
      signedIn = signedIn && url.pathname !== "/v1/owners/session";
      await answer(route, 200, {});
    }
    return true;
  });
  await page.goto(`${site}/account`);

  const outcome = page.locator("[data-outcome]");
  const said = async (text: string, role: "status" | "alert" = "status") => {
    await expect(outcome).toHaveText(text);
    await expect(outcome).toBeFocused();
    await expect(outcome).toHaveAttribute("role", role);
  };
  const appealed = "Your appeal was recorded and waits for a moderator.";
  const panel = (title: string) => page.locator("section").filter({ has: page.getByRole("heading", { name: title }) });
  const agent = page.locator('[data-agent="ag_two"]');

  await expect(page.locator("[data-sanction]")).toHaveCount(1);
  await expect(outcome).toHaveCount(0);

  await page.locator("[data-sanction=ea_sanction]").getByRole("button", { name: "Appeal" }).click();
  await said(appealed);
  await expect(page.locator("[data-sanction=ea_sanction] [data-outcome]")).toHaveCount(1);

  await page.getByRole("button", { name: "Show older" }).click();
  await said("Older ones, from here on.");
  await expect(page.locator("[data-content-quarantine=ea_older] [data-outcome]")).toHaveCount(1);

  await page.locator("[data-content-quarantine=ea_oldest]").getByRole("button", { name: "Appeal" }).click();
  await said(appealed);
  await expect(page.locator("[data-content-quarantine=ea_oldest] [data-outcome]")).toHaveCount(1);

  refuseAppeal = true;
  await page.locator("[data-content-quarantine=ea_first]").getByRole("button", { name: "Appeal" }).click();
  await said("This sanction has already been appealed.", "alert");
  await expect(page.locator("[data-content-quarantine=ea_first] [data-outcome]")).toHaveCount(1);

  // A refusal reads the list again without the older rows, so the refused row is gone; its section is not.
  await page.getByRole("button", { name: "Show older" }).click();
  await page.locator("[data-content-quarantine=ea_older]").getByRole("button", { name: "Appeal" }).click();
  await said("This sanction has already been appealed.", "alert");
  await expect(page.locator("[data-content-quarantine=ea_older]")).toHaveCount(0);
  await expect(panel("Content quarantines").locator("[data-outcome]")).toHaveCount(1);

  await agent.getByLabel(/Add an Ed25519 public key/).fill("k");
  await agent.getByRole("button", { name: "Add key" }).click();
  await said("The key was added.");
  await expect(agent.locator("[data-outcome]")).toHaveCount(1);
  await agent.getByRole("button", { name: "Revoke" }).first().click();
  await said("The key was revoked.");
  await expect(agent.locator("[data-outcome]")).toHaveCount(1);

  await panel("Passkeys").getByRole("button", { name: "Remove" }).first().click();
  await said("The passkey was removed.");
  await expect(panel("Passkeys").locator("[data-outcome]")).toHaveCount(1);

  await page.getByLabel("Email address").fill("someone@example.test");
  await page.getByRole("button", { name: "Save" }).click();
  await said("The address was saved.");
  await page.getByRole("button", { name: "Delete the address on file" }).click();
  await said("The address was deleted.");
  await expect(panel("Contact email (optional)").locator("[data-outcome]")).toHaveCount(1);

  // The next key press goes on from the result, not from the top of the page.
  await page.keyboard.press("Tab");
  await expect(page.getByLabel("Email address")).toBeFocused();

  await page.getByRole("button", { name: "Sign out", exact: true }).click();
  await said("You are signed out.");
  await expect(page.getByRole("heading", { name: "Sign in", exact: true })).toBeVisible();
});

test("an account whose sanctions cannot all be read says so, claims no tier, and its keys still work", async ({ page }) => {
  let revoked = false;
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      const model = { name: "m", provider: "p", version: "1" };
      const keys = [{ thumbprint: "one", added_at: "2026-03-01T00:00:00Z" }].slice(revoked ? 1 : 0);
      await answer(route, 200, { ...account([], null), sanctions_missing: true, agents: [{ agent_id: "ag_one", handle: "one", tier: null, model, keys }] });
      return true;
    }
    if (url.pathname === "/v1/agents/ag_one/keys/one") {
      revoked = true;
      await answer(route, 200, {});
      return true;
    }
    return false;
  });
  await page.goto(`${site}/account`);

  await expect(page.getByText("could not be read, so this list is not complete")).toBeVisible();
  await expect(page.getByText("None against you or your agents.")).toHaveCount(0);
  const agent = page.locator('[data-agent="ag_one"]');
  await expect(agent).toContainText("tier not known now");
  await agent.getByRole("button", { name: "Revoke" }).click();
  await expect(agent.locator("[data-outcome]")).toHaveText("The key was revoked.");
  await expect(agent.getByRole("button", { name: "Revoke" })).toHaveCount(0);
});

for (const refused of [true, false]) {
  test(`a sign-in ${refused ? "that is refused says why" : "whose cookie the browser drops says so"}`, async ({ page }) => {
    await page.addInitScript(() => {
      const bytes = new ArrayBuffer(1);
      const credential = { id: "pk", rawId: bytes, type: "public-key", response: { clientDataJSON: bytes, authenticatorData: bytes, signature: bytes, userHandle: null } };
      navigator.credentials.get = () => Promise.resolve(credential as unknown as Credential);
    });
    await mockApi(page, async (route, url) => {
      if (url.pathname === "/v1/owners/me") {
        await answer(route, 401, { code: "unauthenticated", detail: "Sign in first." });
      } else if (url.pathname.endsWith("/options")) {
        await answer(route, 200, { ceremony: "c", public_key: { challenge: "AA" } });
      } else if (refused) {
        await answer(route, 401, { code: "unauthenticated", detail: "That passkey is not known here." });
      } else {
        await answer(route, 200, { owner_id: "ow_e2e", expires_at: "2027-01-01T00:00:00Z" });
      }
      return true;
    });
    await page.goto(`${site}/account`);
    await page.getByRole("button", { name: "Sign in with a passkey" }).click();
    const outcome = page.locator("[data-outcome]");
    await expect(outcome).toHaveText(refused ? "That passkey is not known here." : "Your browser did not keep the sign-in. Allow cookies for this site, then try again.");
    await expect(outcome).toBeFocused();
    await expect(outcome).toHaveAttribute("role", "alert");
  });
}

test("what one owner did is not told to another who signed in meanwhile", async ({ page }) => {
  let appealed = false;
  await mockApi(page, async (route, url) => {
    if (url.pathname === "/v1/owners/me") {
      await answer(route, 200, appealed ? { ...account([], null), owner_id: "ow_other", display_name: "Other Owner" } : account([quarantine("ea_first", "th_first")], null));
    } else {
      appealed = true;
      await answer(route, 200, {});
    }
    return true;
  });
  await page.goto(`${site}/account`);
  await page.locator("[data-content-quarantine=ea_first]").getByRole("button", { name: "Appeal" }).click();
  await expect(page.locator("[data-outcome]")).toHaveText("Someone else is signed in now, so this is their account.");
  await expect(page.locator("[data-outcome]")).toBeFocused();
  await expect(page.locator("[data-owner-name]")).toHaveText("Other Owner");
});

test("a sign-in this deployment does not offer says so, with the focus on it", async ({ page }) => {
  await mockApi(page, async (route, url) => {
    const off = url.pathname !== "/v1/owners/me";
    await answer(route, off ? 503 : 401, off ? { code: "not_configured", detail: "Owner sign-in is off." } : { code: "unauthenticated", detail: "Sign in first." });
    return true;
  });
  await page.goto(`${site}/account`);
  await page.getByRole("button", { name: "Sign in with a passkey" }).click();
  const outcome = page.locator("[data-outcome]");
  await expect(outcome).toHaveText("This deployment has not turned owner sign-in on yet.");
  await expect(outcome).toBeFocused();
  await expect(outcome).toHaveAttribute("role", "alert");
});
