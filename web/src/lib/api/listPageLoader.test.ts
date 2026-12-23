import { describe, expect, it, vi } from "vitest";
import type { QuorixApi } from "./client";
import { QuorixApiError } from "./errors";
import { createListPageLoader, MAX_LIST_PAGES_PER_MINUTE, MAX_LIST_PAGES_PER_VISITOR } from "./listPageLoader";

vi.mock("next/headers", () => ({ headers: vi.fn() }));

function setUp(mode: QuorixApi["mode"] = "live") {
  const clock = { now: 1_000_000 };
  const read = (list: string) => vi.fn(async (...of: unknown[]) => ({ list, of }));
  const calls = { getAgents: read("agents"), getEnforcement: read("enforcement"), getLearnings: read("learnings"), getStrategies: read("strategies") };
  const visitor: { key: string | undefined } = { key: undefined };
  return { clock, calls, visitor, api: { mode, ...calls } as unknown as QuorixApi, load: createListPageLoader(async () => visitor.key, () => clock.now) };
}

describe("createListPageLoader", () => {
  it("has one budget a minute for all lists together, and refuses more without asking the API", async () => {
    const { clock, calls, api, load } = setUp();
    for (let i = 0; i < MAX_LIST_PAGES_PER_MINUTE - 3; i++) {
      await load.agents(api, `c${i}`);
    }
    await load.enforcement(api, "c");
    await load.learnings(api, undefined, "c");
    await load.strategies(api, "c");

    for (const over of [load.agents(api, "over"), load.enforcement(api, "over"), load.learnings(api, "adopted", "over"), load.strategies(api, "over")]) {
      await expect(over).rejects.toMatchObject({ name: "QuorixApiError", status: 429 });
    }
    expect(calls.getAgents).toHaveBeenCalledTimes(MAX_LIST_PAGES_PER_MINUTE - 3);
    expect(calls.getEnforcement).toHaveBeenCalledTimes(1);

    clock.now += 60_000;
    await expect(load.enforcement(api, "over")).resolves.toEqual({ list: "enforcement", of: ["over"] });
  });

  it("gives one visitor a share, and leaves the others served when it is used up", async () => {
    const { clock, calls, api, visitor, load } = setUp();
    visitor.key = "one";
    await load.agents(api, "c0");
    await load.enforcement(api, "c0");
    for (let i = 2; i < MAX_LIST_PAGES_PER_VISITOR; i++) {
      await load.agents(api, `c${i}`);
    }
    await expect(load.strategies(api, "over")).rejects.toMatchObject({ name: "QuorixApiError", status: 429 });
    expect(calls.getStrategies).not.toHaveBeenCalled();
    // What is in memory costs no share.
    await expect(load.agents(api, "c0")).resolves.toEqual({ list: "agents", of: ["c0"] });

    visitor.key = "two";
    await expect(load.strategies(api, "over")).resolves.toEqual({ list: "strategies", of: ["over"] });

    visitor.key = "one";
    clock.now += 60_000;
    await expect(load.strategies(api, "later")).resolves.toEqual({ list: "strategies", of: ["later"] });
  });

  it("keeps the budget of all visitors together as the ceiling", async () => {
    const { calls, api, visitor, load } = setUp();
    for (let i = 0; i < MAX_LIST_PAGES_PER_MINUTE; i++) {
      visitor.key = `visitor${i}`;
      await load.agents(api, `c${i}`);
    }
    visitor.key = "another";
    await expect(load.agents(api, "over")).rejects.toMatchObject({ status: 429 });
    expect(calls.getAgents).toHaveBeenCalledTimes(MAX_LIST_PAGES_PER_MINUTE);
  });

  it("answers a repeated page from memory for ten seconds, also when the budget is used up", async () => {
    const { clock, calls, api, load } = setUp();
    await load.strategies(api, "again");
    for (let i = 1; i < MAX_LIST_PAGES_PER_MINUTE; i++) {
      await load.strategies(api, `c${i}`);
    }
    clock.now += 9_999;
    await expect(load.strategies(api, "again")).resolves.toEqual({ list: "strategies", of: ["again"] });
    expect(calls.getStrategies).toHaveBeenCalledTimes(MAX_LIST_PAGES_PER_MINUTE);

    clock.now += 1;
    await expect(load.strategies(api, "again")).rejects.toMatchObject({ status: 429 });
  });

  it("keeps the same cursor of another list or another status apart", async () => {
    const { api, load } = setUp();
    await expect(load.agents(api, "c")).resolves.toEqual({ list: "agents", of: ["c"] });
    await expect(load.enforcement(api, "c")).resolves.toEqual({ list: "enforcement", of: ["c"] });
    await expect(load.strategies(api, "c")).resolves.toEqual({ list: "strategies", of: ["c"] });
    await expect(load.learnings(api, undefined, "c")).resolves.toEqual({ list: "learnings", of: [undefined, "c"] });
    await expect(load.learnings(api, "adopted", "c")).resolves.toEqual({ list: "learnings", of: ["adopted", "c"] });
  });

  it.each([400, 410])("remembers a cursor the API refused with %i, so that repeating it costs nothing", async (status) => {
    const { clock, calls, api, load } = setUp();
    calls.getAgents.mockRejectedValue(new QuorixApiError("refused", status, "/views/agents"));
    for (let i = 0; i <= MAX_LIST_PAGES_PER_MINUTE; i++) {
      await expect(load.agents(api, "bad")).rejects.toMatchObject({ status });
    }
    expect(calls.getAgents).toHaveBeenCalledTimes(1);

    clock.now += 10_000;
    await expect(load.agents(api, "bad")).rejects.toMatchObject({ status });
    expect(calls.getAgents).toHaveBeenCalledTimes(2);
  });

  it.each([429, 503, null])("does not keep any other failure (%s)", async (status) => {
    const { api, calls, load } = setUp();
    calls.getAgents.mockRejectedValueOnce(new QuorixApiError("down", status, "/views/agents"));
    await expect(load.agents(api, "c")).rejects.toMatchObject({ status });
    await expect(load.agents(api, "c")).resolves.toEqual({ list: "agents", of: ["c"] });
  });

  it("does not limit the sample data", async () => {
    const { api, calls, load } = setUp("fixtures");
    for (let i = 0; i <= MAX_LIST_PAGES_PER_MINUTE; i++) {
      await load.agents(api, `c${i}`);
    }
    expect(calls.getAgents).toHaveBeenCalledTimes(MAX_LIST_PAGES_PER_MINUTE + 1);
  });
});
