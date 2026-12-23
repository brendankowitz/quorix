import { expect, it, vi } from "vitest";
import { createBudgetedLoader, MAX_REQUESTS_PER_MINUTE } from "./budgetedLoader";
import type { QuorixApi } from "./client";
import { loadGraph } from "./graphLoader";

it("limits what this server asks of the API, by node", async () => {
  const getGraph = vi.fn(async () => null);
  const api = { mode: "live", getGraph } as unknown as QuorixApi;
  for (let i = 0; i < MAX_REQUESTS_PER_MINUTE; i++) {
    await loadGraph(api, `th_${i}`);
  }
  await loadGraph(api, "th_0");
  await expect(loadGraph(api, "th_over")).rejects.toMatchObject({ status: 429 });
  expect(getGraph).toHaveBeenCalledTimes(MAX_REQUESTS_PER_MINUTE);
});

it("keeps a node that was not found for two seconds, so a published or restored one shows promptly", async () => {
  const clock = { now: 1_000_000 };
  const load = vi.fn<(api: QuorixApi, node: string) => Promise<string | null>>().mockResolvedValue("found").mockResolvedValueOnce(null);
  const get = createBudgetedLoader("/views/graph", (node: string) => node, load, () => clock.now);
  const api = { mode: "live" } as unknown as QuorixApi;
  expect(await get(api, "th_1")).toBeNull();
  clock.now += 1_999;
  expect(await get(api, "th_1")).toBeNull();
  clock.now += 1;
  expect(await get(api, "th_1")).toBe("found");
  clock.now += 9_999;
  expect(await get(api, "th_1")).toBe("found");
  expect(load).toHaveBeenCalledTimes(2);
});
