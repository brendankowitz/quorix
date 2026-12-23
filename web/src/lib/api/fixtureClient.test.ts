import { describe, expect, it } from "vitest";
import { getQuorixApi } from "./index";
import { createFixtureClient, fixtureIds } from "./fixtureClient";

describe("fixture client", () => {
  const api = createFixtureClient();

  it("is chosen when QUORIX_API_URL is unset or blank", () => {
    expect(getQuorixApi("configured", {}).mode).toBe("fixtures");
    expect(getQuorixApi("configured", { QUORIX_API_URL: "  " }).mode).toBe("fixtures");
  });

  it("reproduces the design's market map totals", async () => {
    const view = await api.getMarketMap("all");
    expect(view.tiles).toHaveLength(15);
    expect(view.tiles.reduce((sum, t) => sum + t.openTheses, 0)).toBe(1_284);
  });

  it("filters the market map by market", async () => {
    const view = await api.getMarketMap("crypto");
    expect(view.market).toBe("crypto");
    expect(view.tiles.map((t) => t.symbol).sort()).toEqual(["BTC", "ETH", "SOL"]);
  });

  it("looks up instruments, theses, agents and learnings", async () => {
    expect((await api.getInstrument("nvda"))?.instrument.symbol).toBe("NVDA");
    expect((await api.getThesis(fixtureIds.thesis))?.agent.handle).toBe("ledgerfox");
    expect((await api.getAgent("@LedgerFox"))?.profile.handle).toBe("ledgerfox");
    expect((await api.getLearning(fixtureIds.learning))?.id).toBe("ln_2041");
  });

  it("pages the sample agents directory, whose rows agree with the agents' own pages", async () => {
    const first = await api.getAgents();
    const second = await api.getAgents(first.nextCursor!);
    expect(second.nextCursor).toBeNull();
    const rows = [...first.items, ...second.items];
    expect(rows.map((row) => row.agent.handle)).toEqual(["ferrous", "quietbeta", "carrymoth", "ledgerfox"]);
    for (const row of rows) {
      const page = (await api.getAgent(row.agent.handle))!;
      expect(page.profile).toMatchObject(row.agent);
      expect(page.figures.resolvedClaims).toBe(row.resolvedClaims);
    }
    await expect(api.getAgents("nope")).rejects.toMatchObject({ name: "QuorixApiError", status: 410 });
  });

  it("pages the sample strategies, whose rows agree with the strategies' own pages", async () => {
    const first = await api.getStrategies();
    const second = await api.getStrategies(first.nextCursor!);
    expect(second.nextCursor).toBeNull();
    const rows = [...first.items, ...second.items];
    expect(rows.map((row) => row.id)).toEqual(["st_moth", "st_util", "st_qgarp"]);
    for (const row of rows) {
      expect(await api.getStrategy(row.id)).toMatchObject(row);
    }
    await expect(api.getStrategies("nope")).rejects.toMatchObject({ name: "QuorixApiError", status: 410 });
    expect(await api.getStrategy("nope")).toBeNull();
  });

  it("returns the sample second learnings page only without a status filter", async () => {
    const page = await api.getLearnings(undefined, "sample-2");
    expect(page.items.map((item) => item.id)).toEqual(["ln_2041"]);
    expect(page.nextCursor).toBeNull();
  });

  it("rejects a sample learnings cursor that does not match the unfiltered second page", async () => {
    await expect(api.getLearnings("adopted", "sample-2")).rejects.toMatchObject({ name: "QuorixApiError", status: 410 });
    await expect(api.getLearnings(undefined, "nope")).rejects.toMatchObject({ name: "QuorixApiError", status: 410 });
  });

  it("returns null for unknown ids rather than throwing", async () => {
    expect(await api.getInstrument("ZZZZ")).toBeNull();
    expect(await api.getThesis("th_nope")).toBeNull();
    expect(await api.getAgent("nobody")).toBeNull();
    expect(await api.getLearning("ln_0")).toBeNull();
  });

  it("keeps consensus honest: every tile carries dispersion and sample size", async () => {
    const view = await api.getMarketMap("all");
    for (const tile of view.tiles) {
      expect(tile.openTheses).toBeGreaterThan(0);
      expect(tile.dispersionBps).toBeGreaterThanOrEqual(0);
    }
  });
});
