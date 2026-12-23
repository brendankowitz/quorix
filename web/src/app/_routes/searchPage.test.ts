import { renderToStaticMarkup } from "react-dom/server";
import { afterAll, beforeEach, describe, expect, it, vi } from "vitest";
import { QuorixApiError } from "@/lib/api/errors";
import { searchExample } from "@/lib/fixtures/search";
import { renderSearchPage } from "./searchPage";

const search = vi.hoisted(() => vi.fn());
vi.mock("next/navigation", () => ({ usePathname: () => "/search" }));
vi.mock("@/lib/api", async (original) => ({ ...(await original<typeof import("@/lib/api")>()), getQuorixApi: () => ({ search }) }));

const page = async (params: Record<string, string>) => renderToStaticMarkup(await renderSearchPage("configured", "/search", Promise.resolve(params)));

describe("renderSearchPage", () => {
  beforeEach(() => {
    search.mockReset();
    // Past the ten seconds a result is kept and the minute of the budget.
    vi.useFakeTimers({ now: Date.now() + 61_000, toFake: ["Date"] });
  });

  afterAll(() => {
    vi.useRealTimers();
  });

  it("asks the API only for a search it could run", async () => {
    expect(await page({})).toContain("What search covers");
    expect(await page({ q: "one two three four five six seven" })).toContain("too many words");
    expect(search).not.toHaveBeenCalled();
  });

  it("passes the words and filters on", async () => {
    search.mockResolvedValue(searchExample);
    expect(await page({ q: "growth", market: "us" })).toContain("Quality growth at a fair price");
    expect(search).toHaveBeenCalledWith({ query: "growth", market: "us" });
  });

  it.each([
    [400, "Choose the filters again."],
    [410, "This link is no longer valid."],
    [429, "Search is busy."],
  ])("explains a %i from the API and keeps the words", async (status, message) => {
    search.mockRejectedValue(new QuorixApiError("refused", status, "/views/search"));
    const html = await page({ q: "growth" });
    expect(html).toContain(message);
    expect(html).toContain('value="growth"');
  });

  it("leaves any other failure to the error page", async () => {
    search.mockRejectedValue(new QuorixApiError("down", 500, "/views/search"));
    await expect(page({ q: "growth" })).rejects.toThrow("down");
  });
});
