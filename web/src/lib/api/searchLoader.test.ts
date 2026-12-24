import { describe, expect, it, vi } from "vitest";
import { searchExample } from "@/lib/fixtures/search";
import type { QuorixApi } from "./client";
import { createSearchLoader, MAX_SEARCHES_PER_MINUTE, MAX_SEARCHES_PER_VISITOR } from "./searchLoader";

function setUp(mode: QuorixApi["mode"] = "live") {
  const clock = { now: 1_000_000, visitor: undefined as string | undefined };
  const search = vi.fn(async () => searchExample);
  return { clock, search, api: { mode, search } as unknown as QuorixApi, load: createSearchLoader(async () => clock.visitor, () => clock.now) };
}

describe("createSearchLoader", () => {
  it("refuses a search over the minute's budget without asking the API, and allows one again as the minute passes", async () => {
    const { clock, search, api, load } = setUp();
    await load(api, { query: "first" });
    clock.now += 30_000;
    for (let i = 1; i < MAX_SEARCHES_PER_MINUTE; i++) {
      await load(api, { query: `word${i}` });
    }

    await expect(load(api, { query: "over" })).rejects.toMatchObject({ status: 429 });
    expect(search).toHaveBeenCalledTimes(MAX_SEARCHES_PER_MINUTE);

    clock.now += 30_000;
    await load(api, { query: "over" });
    await expect(load(api, { query: "over again" })).rejects.toMatchObject({ status: 429 });
  });

  it("answers a repeated search from memory for ten seconds, by its words and filters", async () => {
    const { clock, search, api, load } = setUp();
    await load(api, { query: "copper" });
    clock.now += 9_999;
    await load(api, { query: "copper" });
    expect(search).toHaveBeenCalledTimes(1);

    await load(api, { query: "copper", type: "thesis" });
    clock.now += 1;
    await load(api, { query: "copper" });
    expect(search).toHaveBeenCalledTimes(3);
  });

  it("refuses one visitor over their share while another still searches", async () => {
    const { clock, search, api, load } = setUp();
    clock.visitor = "a";
    for (let i = 0; i < MAX_SEARCHES_PER_VISITOR; i++) {
      await load(api, { query: `word${i}` });
    }
    await expect(load(api, { query: "over" })).rejects.toMatchObject({ status: 429 });

    clock.visitor = "b";
    await load(api, { query: "over" });
    expect(search).toHaveBeenCalledTimes(MAX_SEARCHES_PER_VISITOR + 1);
  });

  it("does not keep a failure", async () => {
    const { search, api, load } = setUp();
    search.mockRejectedValueOnce(new Error("down"));
    await expect(load(api, { query: "copper" })).rejects.toThrow("down");
    await expect(load(api, { query: "copper" })).resolves.toBe(searchExample);
  });

  it("does not limit the sample data", async () => {
    const { search, api, load } = setUp("fixtures");
    for (let i = 0; i <= MAX_SEARCHES_PER_MINUTE; i++) {
      await load(api, { query: "copper" });
    }
    expect(search).toHaveBeenCalledTimes(MAX_SEARCHES_PER_MINUTE + 1);
  });
});
