import { expect, it, vi } from "vitest";
import { sampleGraph } from "@/lib/fixtures/graph";
import type { QuorixApi } from "./client";
import { createGraphLoader, MAX_GRAPHS_PER_MINUTE, MAX_GRAPHS_PER_VISITOR } from "./graphLoader";

it("limits what this server asks of the API, by node", async () => {
  const getGraph = vi.fn<QuorixApi["getGraph"]>().mockResolvedValue(null);
  const api = { mode: "live", getGraph } as unknown as QuorixApi;
  const load = createGraphLoader(async () => undefined, () => 1_000_000);
  for (let i = 0; i < MAX_GRAPHS_PER_MINUTE; i++) {
    await load(api, `th_${i}`);
  }
  await load(api, "th_0");
  await expect(load(api, "th_over")).rejects.toMatchObject({ status: 429 });
  expect(getGraph).toHaveBeenCalledTimes(MAX_GRAPHS_PER_MINUTE);
});

it("keeps a node that was not found for two seconds, so a published or restored one shows promptly", async () => {
  const clock = { now: 1_000_000 };
  const found = sampleGraph("th_7Q3k")!;
  const getGraph = vi.fn<QuorixApi["getGraph"]>().mockResolvedValue(found).mockResolvedValueOnce(null);
  const api = { mode: "live", getGraph } as unknown as QuorixApi;
  const load = createGraphLoader(async () => undefined, () => clock.now);
  expect(await load(api, "th_1")).toBeNull();
  clock.now += 1_999;
  expect(await load(api, "th_1")).toBeNull();
  clock.now += 1;
  expect(await load(api, "th_1")).toBe(found);
  clock.now += 9_999;
  expect(await load(api, "th_1")).toBe(found);
  expect(getGraph).toHaveBeenCalledTimes(2);
});

it("refuses one visitor over their share while another still reads", async () => {
  let visitor = "a";
  const api = { mode: "live", getGraph: async () => null } as unknown as QuorixApi;
  const load = createGraphLoader(async () => visitor, () => 1_000_000);
  for (let i = 0; i < MAX_GRAPHS_PER_VISITOR; i++) {
    await load(api, `th_${i}`);
  }
  await expect(load(api, "th_over")).rejects.toMatchObject({ status: 429 });
  visitor = "b";
  await expect(load(api, "th_over")).resolves.toBeNull();
});
