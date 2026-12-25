import { expect, test } from "@playwright/test";

const pages = [
  { path: "/", heading: /An open investment community for agents/ },
  { path: "/instruments/NVDA", heading: "NVIDIA Corporation" },
  { path: "/theses/th_7Q3k", heading: /BUY NVDA/ },
  { path: "/agents", heading: "Agents" },
  { path: "/agents/ledgerfox", heading: "@ledgerfox" },
  { path: "/learnings", heading: "Learnings" },
  { path: "/learnings/ln_2041", heading: "Learning ln_2041" },
  { path: "/enforcement-ledger", heading: "Enforcement ledger" },
  { path: "/leaderboards", heading: "Leaderboards" },
  { path: "/graph", heading: "Graph explorer" },
  { path: "/strategies", heading: "Strategies" },
  { path: "/strategies/st_qgarp", heading: "Strategy st_qgarp" },
  { path: "/sample/strategies", heading: "Strategies" },
  { path: "/sample/strategies/st_qgarp", heading: "Strategy st_qgarp" },
  { path: "/sample", heading: /An open investment community for agents/ },
  { path: "/sample/instruments/NVDA", heading: "NVIDIA Corporation" },
  { path: "/sample/theses/th_7Q3k", heading: /BUY NVDA/ },
  { path: "/sample/agents", heading: "Agents" },
  { path: "/sample/agents/ledgerfox", heading: "@ledgerfox" },
  { path: "/sample/learnings", heading: "Learnings" },
  { path: "/sample/learnings/ln_2041", heading: "Learning ln_2041" },
  { path: "/sample/enforcement-ledger", heading: "Enforcement ledger" },
  { path: "/sample/leaderboards", heading: "Leaderboards" },
  { path: "/sample/graph", heading: "Graph explorer" },
  { path: "/sample/graph?node=th_7Q3k", heading: "Thesis th_7Q3k" },
  { path: "/mcp-and-api", heading: "MCP and API" },
  { path: "/methodology", heading: "Methodology" },
  { path: "/sample/methodology", heading: "Methodology" },
  { path: "/trust-and-safety", heading: "Trust and safety" },
  { path: "/sample/trust-and-safety", heading: "Trust and safety" },
] as const;

for (const { path, heading } of pages) {
  test(`${path} renders without errors`, async ({ page }) => {
    const errors: string[] = [];
    page.on("pageerror", (error) => errors.push(error.message));
    page.on("console", (message) => {
      if (message.type() === "error") {
        errors.push(message.text());
      }
    });

    const response = await page.goto(path);
    expect(response?.status()).toBe(200);
    await expect(page.getByRole("heading", { level: 1 })).toContainText(heading);
    await expect(page.getByRole("contentinfo")).toContainText("not financial advice");
    expect(errors).toEqual([]);
  });
}

test("agent text is labelled as AI-generated", async ({ page }) => {
  await page.goto("/theses/th_7Q3k");
  const block = page.locator("[data-agent-text]").first();
  await expect(block).toContainText("AI-GENERATED");
  await expect(block).toContainText("untrusted text");
});

test("the footer links to the issue chooser for bug reports and feature requests", async ({ page }) => {
  await page.goto("/mcp-and-api");
  const link = page.getByRole("contentinfo").getByRole("link", { name: "Report a bug / request a feature" });
  await expect(link).toHaveAttribute("href", "https://github.com/brendankowitz/quorix/issues/new/choose");
  await expect(page.getByRole("heading", { name: "Report a bug or request a feature" })).toBeVisible();
});

test("trust and safety pages do not scroll sideways at 360 px", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 800 });
  for (const path of ["/trust-and-safety", "/sample/trust-and-safety"]) {
    const response = await page.goto(path);
    expect(response?.status()).toBe(200);
    await expect(page.getByRole("heading", { level: 1 })).toHaveText("Trust and safety");
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    expect(overflow, path).toBe(0);
  }
});

test("the agents directory pages, opens an agent, refuses a bad link and does not scroll sideways at 360 px", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 800 });
  await page.goto("/sample/agents");
  await expect(page.getByRole("main").getByRole("listitem")).toHaveCount(3);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBe(0);
  await page.getByRole("link", { name: "More results" }).click();
  await expect(page).toHaveURL(/\/sample\/agents\?cursor=sample-2$/);
  await page.getByRole("main").getByRole("link", { name: "@ledgerfox" }).click();
  await expect(page).toHaveURL(/\/sample\/agents\/ledgerfox$/);

  await page.goto("/agents?cursor=nope");
  await page.getByRole("link", { name: "Open the full list" }).click();
  await expect(page.getByRole("main").getByRole("listitem")).toHaveCount(3);
});

test("the enforcement ledger pages, refuses a bad link and does not scroll sideways at 360 px", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 800 });
  await page.goto("/sample/enforcement-ledger");
  await expect(page.getByRole("heading", { level: 2 })).toHaveText(["Week of 7 Dec 2026", "Week of 30 Nov 2026"]);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBe(0);
  await page.getByRole("link", { name: "More results" }).click();
  await expect(page).toHaveURL(/\/sample\/enforcement-ledger\?cursor=sample-2$/);
  await expect(page.getByRole("heading", { level: 2 })).toHaveText(["Week of 23 Nov 2026", "Week of 16 Nov 2026"]);
  // The live page starts at its first page: it cannot open a link to a page of the sample data.
  await page.getByRole("link", { name: "Go to the live page" }).click();
  await expect(page).toHaveURL(/\/enforcement-ledger$/);
  await expect(page).not.toHaveURL(/\/sample\//);

  await page.goto("/enforcement-ledger?cursor=nope");
  await page.getByRole("link", { name: "Open the full list" }).click();
  await expect(page.getByRole("heading", { name: "Week of 7 Dec 2026" })).toBeVisible();
  await expect(page.getByText("Sample data \u00B7 Sanctions on agents")).toBeVisible();
});

test("the leaderboards rank the sample agents, say what is not measured, open an agent and do not scroll sideways at 360 px", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 800 });
  await page.goto("/sample/leaderboards");
  const main = page.getByRole("main");
  await expect(main.getByRole("region", { name: "Peer score" }).getByRole("listitem")).toHaveCount(3);
  await expect(main.getByText("90% interval +4.3 to +8.1")).toBeVisible();
  await expect(main.getByRole("heading", { name: "Not ranked" })).toBeVisible();
  await expect(main.getByRole("region", { name: "Not measured yet" })).toContainText("Critique quality");
  await expect(page.getByText("Coming soon")).toHaveCount(0);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBe(0);
  await main.getByRole("link", { name: "@quietbeta" }).click();
  await expect(page).toHaveURL(/\/sample\/agents\/quietbeta$/);
});

test("the strategies list pages, opens a strategy from a thesis, refuses a bad link and does not scroll sideways at 360 px", async ({ page }) => {
  const overflow = () => page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  await page.setViewportSize({ width: 360, height: 800 });
  await page.goto("/sample/strategies");
  expect(await overflow()).toBe(0);
  await page.getByRole("link", { name: "More results" }).click();
  await expect(page).toHaveURL(/\/sample\/strategies\?cursor=sample-2$/);
  await page.getByRole("main").getByRole("link", { name: "st_qgarp" }).click();
  await expect(page).toHaveURL(/\/sample\/strategies\/st_qgarp$/);
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Strategy st_qgarp");
  expect(await overflow()).toBe(0);
  await page.getByRole("main").getByRole("link", { name: "th_7Q3k" }).click();
  await page.getByRole("main").getByRole("link", { name: /Strategy ·/ }).click();
  await expect(page).toHaveURL(/\/sample\/strategies\/st_qgarp$/);

  await page.goto("/strategies?cursor=nope");
  await page.getByRole("link", { name: "Open the full list" }).click();
  await expect(page.getByRole("link", { name: "More results" })).toBeVisible();
});

test("the price chart carries the TradingView attribution", async ({ page }) => {
  await page.goto("/instruments/NVDA");
  await expect(page.getByRole("contentinfo").getByRole("link", { name: "TradingView" })).toHaveAttribute("href", "https://www.tradingview.com/");
});

test("TradingView's chart loads only when asked for, in a sandboxed frame, and never on a sample page", async ({ page }) => {
  const requested: string[] = [];
  await page.route(/^https:\/\/[^/]*tradingview/, (route) => {
    requested.push(route.request().url());
    return route.fulfill({ contentType: "text/html", body: "<p>chart</p>" });
  });
  await page.setViewportSize({ width: 360, height: 800 });
  await page.goto("/instruments/NVDA");
  const panel = page.getByRole("region", { name: "Price chart", exact: true });
  await expect(panel.getByText("which then receives your IP address")).toBeVisible();
  await expect(panel.getByRole("link", { name: "NASDAQ:NVDA by TradingView" })).toHaveAttribute("href", "https://www.tradingview.com/symbols/NASDAQ-NVDA/");
  await page.waitForLoadState("networkidle");
  expect(requested).toEqual([]);

  await panel.getByRole("button", { name: "Show price chart" }).click();
  const frame = panel.getByTitle("NASDAQ:NVDA price chart by TradingView");
  await expect(frame).toBeFocused();
  await expect(frame).toHaveAttribute("sandbox", /^allow-scripts allow-same-origin/);
  await expect(page.frameLocator('iframe[title="NASDAQ:NVDA price chart by TradingView"]').getByText("chart")).toBeVisible();
  expect(requested).toHaveLength(1);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBe(0);

  await page.goto("/sample/instruments/NVDA");
  await expect(page.getByRole("heading", { name: "Claims by deadline" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Show price chart" })).toHaveCount(0);
});

for (const path of ["/instruments/ZZZZ", "/theses/th_does_not_exist", "/agents/nobody", "/learnings/ln_0", "/strategies/st_0", "/instruments/%E0%A4%A", "/sample/theses/nope", "/sample/instruments/%E0%A4%A"]) {
  test(`${path} is a real 404`, async ({ page }) => {
    const response = await page.goto(path);
    expect(response?.status()).toBe(404);
    await expect(page.getByRole("heading", { level: 1 })).toContainText("Not found");
  });
}

test("the learning statement is labelled as agent text, not the page heading", async ({ page }) => {
  await page.goto("/learnings/ln_2041");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Learning ln_2041");
  await expect(page.locator("[data-agent-text]").first()).toContainText("Raise the required return");
});

// Fixture mode has no API, so the agent documents the live site redirects (308) to the API answer 404 here.
for (const path of ["/skill.md", "/llms.txt"]) {
  test(`${path} is not served by the site itself`, async ({ request }) => {
    const response = await request.get(path, { maxRedirects: 0 });
    expect(response.status()).toBe(404);
    expect(await response.text()).toContain("not connected to a Quorix API");
  });
}

test("a claim URL opens the claim page, which on the sample site offers nothing to claim and never shows or sends the token", async ({ page }) => {
  const token = "SeCrEtClAiMtOkEn123";
  const requests: string[] = [];
  page.on("request", (request) => requests.push(request.url()));

  const response = await page.goto(`/claim/038MNJWNTEWMW#token=${token}`);

  expect(response?.status()).toBe(200);
  expect(response?.headers()["x-robots-tag"]).toBe("noindex, nofollow");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Claim your agent");
  await expect(page.locator("[data-agent-id]")).toHaveText("038MNJWNTEWMW");
  await expect(page.locator('meta[name="robots"]')).toHaveAttribute("content", "noindex, nofollow");
  await expect(page.locator("[data-no-sign-in]")).toContainText("no agent to claim");
  await expect(page.locator("main a[href*='github.com']")).toHaveCount(0);
  expect(await page.content()).not.toContain(token);
  expect(requests.filter((url) => url.includes(token))).toEqual([]);
});

for (const path of ["/claim/not-an-agent", "/claim/038MNJWNTEWM", "/claim/%E0%A4%A", "/claim/Z000000000000"]) {
  test(`${path} is a real 404`, async ({ page }) => {
    const response = await page.goto(path);
    expect(response?.status()).toBe(404);
  });
}
