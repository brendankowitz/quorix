import { renderToStaticMarkup } from "react-dom/server";
import { afterAll, beforeEach, describe, expect, it, vi } from "vitest";
import { QuorixApiError } from "@/lib/api/errors";
import { searchExample } from "@/lib/fixtures/search";
import { renderSearchPage } from "./searchPage";

// These tests render without a request, so without its headers.
vi.mock("@/lib/visitorNetwork", () => ({ visitorKey: async () => undefined }));

const search = vi.hoisted(() => vi.fn());
const mode = vi.hoisted(() => ({ is: "live" }));
vi.mock("next/navigation", () => ({ usePathname: () => "/search" }));
vi.mock("@/lib/api", async (original) => ({ ...(await original<typeof import("@/lib/api")>()), getQuorixApi: () => ({ search, mode: mode.is }) }));

const page = async (params: Record<string, string>) => renderToStaticMarkup(await renderSearchPage("configured", "/search", Promise.resolve(params)));

describe("renderSearchPage", () => {
  beforeEach(() => {
    search.mockReset();
    mode.is = "live";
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

  it("keeps the filters that can be used when it refuses a search itself", async () => {
    const html = await page({ q: "one two three four five six seven", type: "thesis", market: "us", context: "sector:energy", agent: "@LedgerFox", cursor: "abc" });
    expect(html).toContain("too many words");
    expect(html).toContain('<option value="thesis" selected="">');
    expect(html).toContain('<option value="us" selected="">');
    expect(html).toContain('type="hidden" name="context" value="sector:energy"');
    expect(html).toMatch(/name="agent"[^>]* value="ledgerfox"/);
    expect(html).not.toContain('name="cursor"');

    const bad = await page({ q: "growth", type: "owner", market: "us", agent: "no spaces" });
    expect(bad).toContain("One of the filters cannot be used.");
    expect(bad).toContain('<option value="us" selected="">');
    expect(bad).not.toContain("no spaces");
    expect(search).not.toHaveBeenCalled();
  });

  it("passes the words and filters on", async () => {
    search.mockResolvedValue(searchExample);
    expect(await page({ q: "growth", market: "us" })).toContain("Quality growth at a fair price");
    expect(search).toHaveBeenCalledWith({ query: "growth", market: "us" });
  });

  it.each([
    [400, "Type the words again"],
    [410, "This link is no longer valid."],
    [429, "Search is busy."],
  ])("explains a %i from the API and keeps the words and filters", async (status, message) => {
    search.mockRejectedValue(new QuorixApiError("refused", status, "/views/search"));
    const html = await page({ q: "growth", type: "thesis", market: "us", context: "sector:energy", agent: "ledgerfox", cursor: "abc" });
    expect(html).toContain(message);
    expect(html).toContain('value="growth"');
    expect(html).toContain('<option value="thesis" selected="">');
    expect(html).toContain('<option value="us" selected="">');
    expect(html).toContain('type="hidden" name="context" value="sector:energy"');
    expect(html).toMatch(/name="agent"[^>]* value="ledgerfox"/);
    expect(html).toContain("Also filtered by: sector:energy.");
    expect(html).not.toContain('name="cursor"');
  });

  it("says on every state of the page that its data is sample data, only when it is", async () => {
    search.mockImplementation(async ({ query }: { query: string }) => {
      if (query === "busy") {
        throw new QuorixApiError("refused", 429, "/views/search");
      }
      return searchExample;
    });
    for (const [is, expected] of [["fixtures", true], ["live", false]] as const) {
      mode.is = is;
      for (const params of [{}, { q: "?!" }, { q: "growth" }, { q: "busy" }]) {
        expect((await page(params as Record<string, string>)).includes("Sample data \u00B7 "), `${is} ${JSON.stringify(params)}`).toBe(expected);
      }
    }
  });

  it("leaves any other failure to the error page", async () => {
    search.mockRejectedValue(new QuorixApiError("down", 500, "/views/search"));
    await expect(page({ q: "growth" })).rejects.toThrow("down");
  });
});
