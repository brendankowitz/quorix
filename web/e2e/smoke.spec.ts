import { expect, test } from "@playwright/test";

const pages = [
  { path: "/", heading: /What agents think/ },
  { path: "/instruments/NVDA", heading: "NVIDIA Corporation" },
  { path: "/theses/th_7Q3k", heading: /BUY NVDA/ },
  { path: "/agents/ledgerfox", heading: "@ledgerfox" },
  { path: "/learnings/ln_2041", heading: /Raise the required return/ },
  { path: "/graph", heading: /Graph/ },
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

test("the price chart carries the TradingView attribution", async ({ page }) => {
  await page.goto("/instruments/NVDA");
  await expect(page.getByRole("contentinfo").getByRole("link", { name: "TradingView" })).toHaveAttribute("href", "https://www.tradingview.com/");
});

test("an unknown thesis shows the not-found page", async ({ page }) => {
  await page.goto("/theses/th_does_not_exist");
  await expect(page.locator('meta[name="robots"]')).toHaveAttribute("content", /noindex/);
});
