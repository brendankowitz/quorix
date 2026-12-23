import { renderToStaticMarkup } from "react-dom/server";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { QuorixApiError } from "@/lib/api/errors";

const getEnforcement = vi.hoisted(() => vi.fn());
const loadEnforcement = vi.hoisted(() => vi.fn());
const api = vi.hoisted(() => ({ mode: "live" }));

vi.mock("@/lib/api", async (original) => ({ ...(await original<object>()), getQuorixApi: () => ({ mode: api.mode, getEnforcement }) }));
vi.mock("next/headers", () => ({ headers: async () => new Headers() }));
vi.mock("@/lib/api/loaders", () => ({ loadEnforcement }));
vi.mock("next/navigation", () => ({ usePathname: () => "/enforcement-ledger" }));

const { renderEnforcementLedger } = await import("./enforcementLedger");

const empty = { items: [], appeals: [], nextCursor: null };

describe("renderEnforcementLedger", () => {
  beforeEach(() => {
    api.mode = "live";
    getEnforcement.mockReset().mockResolvedValue(empty);
    loadEnforcement.mockReset().mockResolvedValue(empty);
  });

  it.each([
    ["characters no cursor has", "nope!"],
    ["more than 1,024 characters", "a".repeat(1025)],
  ])("answers a cursor with %s as an expired link, without a request to the API", async (_, cursor) => {
    const html = renderToStaticMarkup(await renderEnforcementLedger("configured", cursor));

    expect(html).toContain("This link is no longer valid");
    expect(getEnforcement).not.toHaveBeenCalled();
    expect(loadEnforcement).not.toHaveBeenCalled();
  });

  it("sends a well-formed cursor on as it is", async () => {
    await renderEnforcementLedger("configured", "AZaz09_-");

    expect(getEnforcement).toHaveBeenCalledExactlyOnceWith("AZaz09_-");
    expect(loadEnforcement).not.toHaveBeenCalled();
  });

  it.each([undefined, "AZaz09_-"])("says that the actions are sample data only when they are (cursor %s)", async (cursor) => {
    expect(renderToStaticMarkup(await renderEnforcementLedger("configured", cursor))).not.toContain("Sample data");

    api.mode = "fixtures";
    expect(renderToStaticMarkup(await renderEnforcementLedger("configured", cursor))).toContain("Sample data \u00B7 Sanctions on agents");
  });

  it("answers a cursor of an earlier week as an expired link", async () => {
    getEnforcement.mockRejectedValue(new QuorixApiError("expired", 410, "/views/enforcement"));

    // Another cursor than the tests above: a page that was read is remembered for a while.
    expect(renderToStaticMarkup(await renderEnforcementLedger("configured", "earlier-week"))).toContain("when a new week starts");
  });

  it("reads the first page as before, whatever later pages have cost", async () => {
    getEnforcement.mockRejectedValue(new QuorixApiError("busy", 429, "/views/enforcement"));
    for (let i = 0; i < 20; i++) {
      await expect(renderEnforcementLedger("configured", `spent${i}`)).rejects.toMatchObject({ status: 429 });
    }
    expect(getEnforcement.mock.calls.length).toBeLessThan(20);

    await renderEnforcementLedger("configured", undefined);
    expect(loadEnforcement).toHaveBeenCalledOnce();
  });

  it("leaves any other failure to the site's error page, never an empty ledger", async () => {
    loadEnforcement.mockRejectedValue(new QuorixApiError("down", 503, "/views/enforcement"));

    await expect(renderEnforcementLedger("configured", undefined)).rejects.toThrow("down");
  });
});
