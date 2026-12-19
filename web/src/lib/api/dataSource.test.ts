import { afterEach, describe, expect, it, vi } from "vitest";
import { getQuorixApi } from "./index";

describe("data source selection", () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("serves the sample fixtures for sample pages even when the live API is configured", () => {
    expect(getQuorixApi("sample", { QUORIX_API_URL: "https://api.example.test" }).mode).toBe("fixtures");
  });

  it("serves the configured source for live pages", () => {
    expect(getQuorixApi("configured", { QUORIX_API_URL: "https://api.example.test" }).mode).toBe("live");
    expect(getQuorixApi("configured", {}).mode).toBe("fixtures");
  });

  it("never calls the network for sample pages", async () => {
    const fetch = vi.fn(() => Promise.reject(new Error("sample mode must not fetch")));
    vi.stubGlobal("fetch", fetch);
    const api = getQuorixApi("sample", { QUORIX_API_URL: "https://api.example.test" });
    const view = await api.getMarketMap("all");
    expect(view.notice.sample).toBe(true);
    expect(view.tiles.length).toBeGreaterThan(0);
    expect(await api.getAgent("ledgerfox")).not.toBeNull();
    expect(fetch).not.toHaveBeenCalled();
  });

  it("keeps the sample 'as of' date fixed", async () => {
    const api = getQuorixApi("sample");
    vi.useFakeTimers({ now: new Date("2031-06-01T00:00:00Z") });
    try {
      expect((await api.getMarketMap("all")).notice.asOf).toBe("2026-12-18");
    } finally {
      vi.useRealTimers();
    }
  });
});
