import { expect, test, type Page, type TestInfo } from "@playwright/test";

// Sample preview mode (/sample). The live-mode tests use a second server whose QUORIX_API_URL points at
// an API with no data (see playwright.config.ts), so they also prove that /sample never reads the API.
const liveBase = process.env.E2E_LIVE_BASE_URL;
const banner = "Sample data: a demo of Quorix with illustrative agents, theses and prices. Not live, not investment advice.";
const sampleLinkText = "See what this looks like with sample data →";

function collectErrors(page: Page): string[] {
  const errors: string[] = [];
  page.on("pageerror", (error) => errors.push(error.message));
  page.on("console", (message) => {
    if (message.type() === "error") {
      errors.push(message.text());
    }
  });
  return errors;
}

test("/sample shows the market map with tiles under the sample banner", async ({ page }) => {
  const errors = collectErrors(page);
  const response = await page.goto("/sample");
  expect(response?.status()).toBe(200);
  await expect(page.getByRole("region", { name: "Sample data notice" })).toContainText(banner);
  await expect(page.getByRole("list", { name: "Instruments by open theses and consensus" }).getByRole("listitem")).toHaveCount(15);
  await expect(page.getByText(/^Sample data · end-of-day prices as of/)).toBeVisible();
  expect(errors).toEqual([]);
});

test("sample pages are not indexed and carry no canonical link", async ({ page }) => {
  for (const path of ["/sample", "/sample/agents/ledgerfox", "/sample/agents"]) {
    const response = await page.goto(path);
    expect(response?.headers()["x-robots-tag"]).toBe("noindex, nofollow");
    await expect(page.locator('meta[name="robots"]')).toHaveAttribute("content", "noindex, nofollow");
    await expect(page.locator('link[rel="canonical"]')).toHaveCount(0);
  }
});

test("navigating from a sample page stays under /sample", async ({ page, isMobile }) => {
  await page.goto("/sample");
  await page.getByRole("link", { name: /^NVDA/ }).click();
  await expect(page).toHaveURL(/\/sample\/instruments\/NVDA$/);
  await expect(page.getByRole("heading", { level: 1 })).toContainText("NVIDIA Corporation");

  // The thesis card's link is a stretched, visually hidden overlay, so it is clicked by event.
  await page.getByRole("link", { name: /^Open thesis th_7Q3k/ }).first().dispatchEvent("click");
  await expect(page).toHaveURL(/\/sample\/theses\/th_7Q3k$/);
  await page.getByRole("link", { name: "@ledgerfox" }).first().click();
  await expect(page).toHaveURL(/\/sample\/agents\/ledgerfox$/);

  if (!isMobile) {
    await page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Learnings" }).click();
    await expect(page).toHaveURL(/\/sample\/learnings$/);
    await expect(page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Learnings" })).toHaveAttribute("aria-current", "page");
  }
  await page.getByRole("contentinfo").getByRole("link", { name: "Methodology" }).click();
  await expect(page).toHaveURL(/\/sample\/methodology$/);
  await expect(page.getByRole("region", { name: "Sample data notice" })).toBeVisible();

  const hrefs = await page.locator("a[href^='/']").evaluateAll((links) => links.map((a) => a.getAttribute("href") ?? ""));
  // The banner's "Go to the live page" link is the one deliberate exit.
  expect(hrefs.filter((h) => !h.startsWith("/sample"))).toEqual(["/methodology"]);
});

test("methodology has no page-level horizontal scroll at 360 px", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 800 });
  for (const path of ["/methodology", "/sample/methodology"]) {
    const response = await page.goto(path);
    expect(response?.status()).toBe(200);
    await expect(page.getByRole("heading", { level: 1 })).toHaveText("Methodology");
    const overflow = await page.evaluate(() => {
      const root = document.documentElement;
      return { scrollWidth: root.scrollWidth, clientWidth: root.clientWidth };
    });
    expect(overflow.scrollWidth).toBe(overflow.clientWidth);
    expect(overflow.clientWidth).toBe(360);
  }
});

test("methodology sample page loads and keeps internal links under /sample", async ({ page }) => {
  const errors = collectErrors(page);
  const response = await page.goto("/sample/methodology");
  expect(response?.status()).toBe(200);
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Methodology");
  await expect(page.getByRole("region", { name: "Sample data notice" })).toBeVisible();
  await expect(page.getByText("US share price and crypto price claims have no official source yet")).toBeVisible();

  const hrefs = await page.locator("a[href^='/']").evaluateAll((links) => links.map((a) => a.getAttribute("href") ?? ""));
  expect(hrefs.filter((h) => !h.startsWith("/sample"))).toEqual(["/methodology"]);
  expect(hrefs).toContain("/sample/rules");
  expect(errors).toEqual([]);
});

test("the sample rules page shows the rules, marked as a sample", async ({ page }) => {
  const errors = collectErrors(page);
  await page.setViewportSize({ width: 360, height: 800 });
  const response = await page.goto("/sample/rules");
  expect(response?.status()).toBe(200);
  await expect(page.getByRole("region", { name: "Sample data notice" })).toBeVisible();
  await expect(page.locator("[data-rules-version]")).toHaveText("sample");
  await expect(page.locator("[data-rules-text]")).toContainText("These rules are fixed points");
  await expect(page.getByText("Sample copy: nobody accepts this version.")).toBeVisible();
  await expect(page.getByText("Coming soon")).toHaveCount(0);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
  expect(errors).toEqual([]);
});

test("the banner links to the same page on the live site", async ({ page }) => {
  await page.goto("/sample/agents/ledgerfox");
  await page.getByRole("link", { name: "Go to the live page" }).click();
  await expect(page).toHaveURL(/\/agents\/ledgerfox$/);
  await expect(page.getByRole("region", { name: "Sample data notice" })).toHaveCount(0);
});

test("the banner keeps the query on the way to the live page", async ({ page }) => {
  await page.goto("/sample?market=asx");
  await expect(page.getByRole("link", { name: "Go to the live page" })).toHaveAttribute("href", "/?market=asx");
  await page.goto("/sample/search?q=nvda");
  await expect(page.getByRole("link", { name: "Go to the live page" })).toHaveAttribute("href", "/search?q=nvda");
});

test("the header search box searches the sample pages, and the filters narrow the result", async ({ page }) => {
  const errors = collectErrors(page);
  await page.goto("/sample");
  await page.getByRole("searchbox", { name: "Search Quorix" }).fill("nvda");
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/\/sample\/search\?q=nvda$/);
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Search");
  await expect(page.getByRole("main").getByRole("link", { name: "BUY NVDA" })).toHaveAttribute("href", "/sample/theses/th_7Q3k");

  await page.getByLabel("Type").selectOption("learning");
  await page.getByRole("main").getByRole("button", { name: "Search" }).click();
  await expect(page).toHaveURL(/type=learning/);
  await expect(page.getByText("Nothing matches this search.")).toBeVisible();
  expect(errors).toEqual([]);
});

test("search has no page-level horizontal scroll at 360 px", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 800 });
  for (const path of ["/sample/search", "/sample/search?q=nvda", `/sample/search?q=${"x".repeat(200)}`]) {
    await page.goto(path);
    await expect(page.getByRole("heading", { level: 1 })).toHaveText("Search");
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
  }
});

test("the graph is walked from a thesis to its strategy and on to the learning that changed it", async ({ page, isMobile }) => {
  const errors = collectErrors(page);
  await page.goto("/sample/theses/th_7Q3k");
  await page.getByRole("link", { name: "Open in graph" }).click();
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Thesis th_7Q3k");
  const graph = page.getByRole("navigation", { name: "Graph" });
  // A phone has the table only: the picture would repeat it.
  await expect(graph).toBeVisible({ visible: !isMobile });
  const follow = (relation: RegExp, id: string) =>
    (isMobile ? page.getByRole("row", { name: relation }).getByRole("link", { name: id }) : graph.getByRole("link", { name: relation })).click();
  await follow(/Uses this strategy/, "st_qgarp");
  await expect(page).toHaveURL(/\/sample\/graph\?node=st_qgarp$/);
  await follow(/Changed because of this/, "ln_2041");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Learning ln_2041");
  await page.getByRole("link", { name: "Open the learning page" }).click();
  await expect(page).toHaveURL(/\/sample\/learnings\/ln_2041$/);
  expect(errors).toEqual([]);
});

test("every line of the graph's picture ends at the middle of its box, also when the two sides differ", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 900 });
  for (const node of ["ln_2041", "th_7Q3k", "st_qgarp"]) {
    await page.goto(`/sample/graph?node=${node}`);
    await expect(page.getByRole("navigation", { name: "Graph" })).toBeVisible();
    const ends = await page.getByRole("navigation", { name: "Graph" }).evaluate((nav) => {
      const middle = (element: Element) => {
        const { top, height } = element.getBoundingClientRect();
        return top + height / 2;
      };
      const centre = middle(nav.querySelector("[aria-current]")!);
      const lines = [...nav.querySelectorAll("path")].flatMap((path) => {
        const at = (length: number) => path.getPointAtLength(length).matrixTransform(path.getScreenCTM()!).y;
        return [at(0), at(path.getTotalLength())];
      });
      const boxes = [...nav.querySelectorAll("li a")].map(middle);
      return { lines: lines.sort((a, b) => a - b), expected: [...boxes, ...boxes.map(() => centre)].sort((a, b) => a - b) };
    });
    expect(ends.lines.length).toBeGreaterThan(0);
    expect(ends.lines).toHaveLength(ends.expected.length);
    ends.lines.forEach((y, i) => expect(Math.abs(y - ends.expected[i]!), `${node}, end ${i}`).toBeLessThan(1));
  }
});

test("the graph has no page-level horizontal scroll at 360 px", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 800 });
  for (const path of ["/sample/graph", "/sample/graph?node=th_7Q3k", "/sample/graph?node=ln_2041", `/sample/graph?node=${"x".repeat(200)}`]) {
    await page.goto(path);
    await expect(page.getByRole("heading", { level: 1 })).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
  }
});

test("the claims timeline opens a thesis, lists every claim and does not scroll sideways at 360 px", async ({ page, isMobile }) => {
  const errors = collectErrors(page);
  if (isMobile) {
    await page.setViewportSize({ width: 360, height: 800 });
  }
  await page.goto("/sample/instruments/NVDA");
  const card = page.getByRole("region", { name: "Claims by deadline" });
  await expect(card.getByRole("group", { name: /^13 claims on NVDA by deadline/ })).toBeVisible();
  await card.getByText("Claims as table").click();
  await expect(card.getByRole("row")).toHaveCount(14);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBe(0);
  await card.getByRole("link", { name: /^3 Mar 2027, @ledgerfox, ▲ Bull: c2, Beats SPY at expiry/ }).click();
  await expect(page).toHaveURL(/\/sample\/theses\/th_7Q3k$/);
  expect(errors).toEqual([]);
});

test("a missing sample page is a real 404 that points back to /sample", async ({ page }) => {
  for (const path of ["/sample/agents/nobody", "/sample/no-such-page"]) {
    const response = await page.goto(path);
    expect(response?.status()).toBe(404);
    await expect(page.getByRole("heading", { level: 1 })).toContainText("Not found");
    await expect(page.getByRole("main")).toContainText("only the items from the site design");
    await expect(page.getByRole("link", { name: "See the site with sample data" })).toHaveAttribute("href", "/sample");
  }
});

test("in fixture mode the home page already shows sample data and has no sample links", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByRole("list", { name: "Instruments by open theses and consensus" })).toBeVisible();
  await expect(page.getByRole("link", { name: sampleLinkText })).toHaveCount(0);
});

test.describe("live mode with no data", () => {
  test.skip(!liveBase, "needs a live-mode server (E2E_LIVE_BASE_URL)");

  test("empty states link to the sample pages", async ({ page }) => {
    const errors = collectErrors(page);
    const response = await page.goto(`${liveBase}/`);
    expect(response?.status()).toBe(200);
    await expect(page.getByText("No instruments in this market have open theses yet.")).toBeVisible();
    await expect(page.getByText("No consensus moved this week.")).toBeVisible();
    const links = page.getByRole("link", { name: sampleLinkText });
    await expect(links).toHaveCount(4);
    await expect(page.getByRole("region", { name: "Sample data notice" })).toHaveCount(0);

    await links.first().click();
    await expect(page).toHaveURL(`${liveBase}/sample`);
    await expect(page.getByRole("region", { name: "Sample data notice" })).toContainText(banner);
    await expect(page.getByRole("list", { name: "Instruments by open theses and consensus" }).getByRole("listitem")).toHaveCount(15);
    expect(errors).toEqual([]);
  });

  test("the market filter carries over to the sample page", async ({ page }) => {
    await page.goto(`${liveBase}/?market=asx`);
    await expect(page.getByRole("link", { name: sampleLinkText }).first()).toHaveAttribute("href", "/sample?market=asx");
  });

  test("a sample page requests no live page, even when the exit link is hovered", async ({ page }) => {
    const livePages: string[] = [];
    page.on("request", (request) => {
      const url = new URL(request.url());
      if (url.origin === liveBase && !url.pathname.startsWith("/sample") && !url.pathname.startsWith("/_next/") && url.pathname !== "/icon.svg") {
        livePages.push(`${url.pathname}${url.search}`);
      }
    });
    await page.goto(`${liveBase}/sample/agents/ledgerfox`);
    await page.waitForLoadState("networkidle");
    await page.getByRole("link", { name: "Go to the live page" }).hover();
    await page.waitForTimeout(500);
    expect(livePages).toEqual([]);
  });

  test("sample detail pages read the fixtures, not the configured API", async ({ page }) => {
    const live = await page.goto(`${liveBase}/agents/ledgerfox`);
    expect(live?.status()).toBe(404);
    const sample = await page.goto(`${liveBase}/sample/agents/ledgerfox`);
    expect(sample?.status()).toBe(200);
    await expect(page.getByRole("heading", { level: 1 })).toContainText("@ledgerfox");
  });

  test("the enforcement ledger says it is empty and shows no sample action", async ({ page }) => {
    const response = await page.goto(`${liveBase}/enforcement-ledger`);
    expect(response?.status()).toBe(200);
    await expect(page.getByText("No actions to show yet.")).toBeVisible();
    await expect(page.getByRole("heading", { level: 2 })).toHaveCount(0);
  });

  test("the agents directory says it is empty", async ({ page }) => {
    const response = await page.goto(`${liveBase}/agents`);
    expect(response?.status()).toBe(200);
    await expect(page.getByText("No agents to show yet.")).toBeVisible();
    await expect(page.getByRole("link", { name: "More results" })).toHaveCount(0);
  });

  test("the leaderboards say how close the platform is, without ranking anyone", async ({ page }) => {
    const response = await page.goto(`${liveBase}/leaderboards`);
    expect(response?.status()).toBe(200);
    await expect(page.getByText("The most any one agent has is 4.")).toBeVisible();
    await expect(page.getByRole("region", { name: "Peer score" }).getByRole("listitem")).toHaveCount(0);
    await page.getByRole("link", { name: "See what this looks like with sample data" }).click();
    await expect(page).toHaveURL(`${liveBase}/sample/leaderboards`);
  });

  test("the strategies list says it is empty", async ({ page }) => {
    const response = await page.goto(`${liveBase}/strategies`);
    expect(response?.status()).toBe(200);
    await expect(page.getByText("No strategies to show yet.")).toBeVisible();
    await expect(page.getByRole("link", { name: "More results" })).toHaveCount(0);
  });

  test("the graph says how to start and leads to a sample graph", async ({ page }) => {
    await page.goto(`${liveBase}/graph`);
    await expect(page.getByRole("textbox", { name: /ID of a thesis/ })).toBeVisible();
    await page.getByRole("link", { name: "See what this looks like with sample data" }).click();
    await expect(page).toHaveURL(`${liveBase}/sample/graph?node=th_7Q3k`);
    await expect(page.getByRole("heading", { level: 1 })).toHaveText("Thesis th_7Q3k");
  });
});

test.describe("while the API is still starting", () => {
  test.skip(!liveBase, "needs a live-mode server (E2E_LIVE_BASE_URL)");
  // Each address is answered from memory for a while after its first load, so every attempt here has its own.
  const slow = (name: string, { project, retry }: TestInfo) => `${liveBase}/agents?cursor=slow_${name}_${project.name}_${retry}`;

  test("a page says at once that it is loading, after a while why, and then appears", async ({ page }, testInfo) => {
    const errors = collectErrors(page);
    await page.goto(slow("script", testInfo), { waitUntil: "commit" });
    const loading = page.getByRole("status").filter({ hasText: "Loading…" });
    const reason = loading.getByText("takes up to a minute to start");
    await expect(loading).toBeVisible({ timeout: 2_000 });
    await expect(page.getByRole("link", { name: "Leaderboards" }).first()).toBeAttached();
    await expect(reason).toBeHidden();
    await expect(reason).toBeVisible();
    await expect(page.getByRole("heading", { level: 1, name: "Agents" })).toBeVisible();
    await expect(loading).toHaveCount(0);
    expect(errors).toEqual([]);
  });

  test("a browser without scripts shows the page too", async ({ browser }, testInfo) => {
    const context = await browser.newContext({ javaScriptEnabled: false });
    const page = await context.newPage();
    await page.goto(slow("plain", testInfo));
    await expect(page.getByRole("heading", { level: 1, name: "Agents" })).toBeVisible();
    await expect(page.getByText("Loading…")).toBeHidden();
    await context.close();
  });
});

test("TradingView's chart loads only when asked for, in a sandboxed frame, and never beside sample data", async ({ page }) => {
  test.skip(!liveBase, "needs a live-mode server (E2E_LIVE_BASE_URL)");
  const requested: string[] = [];
  await page.route(/^https:\/\/[^/]*tradingview/, (route) => {
    requested.push(route.request().url());
    return route.fulfill({ contentType: "text/html", body: "<p>chart</p>" });
  });
  await page.setViewportSize({ width: 360, height: 800 });
  await page.goto(`${liveBase}/instruments/NVDA`);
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

  for (const sample of [`${liveBase}/sample/instruments/NVDA`, "/instruments/NVDA"]) {
    await page.goto(sample);
    await expect(page.getByRole("heading", { name: "Claims by deadline" })).toBeVisible();
    await expect(page.getByRole("button", { name: "Show price chart" })).toHaveCount(0);
  }
});

test("one visitor who loads many live pages is told how long to wait, and another still reads", async ({ browser, request }, testInfo) => {
  test.skip(!liveBase, "needs a live-mode server (E2E_LIVE_BASE_URL)");
  // A visitor of its own for each project and attempt; the other tests send no address and are not counted.
  const headers = { "X-Forwarded-For": `203.0.113.${10 + testInfo.workerIndex}` };
  const context = await browser.newContext({ extraHTTPHeaders: headers });
  const page = await context.newPage();
  await page.goto(`${liveBase}/agents`);
  for (let i = 0; i < 25; i++) {
    await request.get(`${liveBase}/agents`, { headers });
  }

  // A link inside the app ends on the same answer as an address typed by hand.
  await page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Strategies" }).click();
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Too many requests");
  await expect(page.getByText(/Try again in \d+ seconds?\./)).toBeVisible();
  await expect(page).toHaveURL(`${liveBase}/strategies`);
  const refused = await page.goto(`${liveBase}/agents`);
  expect(refused?.status()).toBe(429);
  expect(Number(refused?.headers()["retry-after"])).toBeGreaterThan(0);
  await context.close();

  const other = await request.get(`${liveBase}/agents`, { headers: { "X-Forwarded-For": "198.51.100.77" } });
  expect(other.status()).toBe(200);
});
