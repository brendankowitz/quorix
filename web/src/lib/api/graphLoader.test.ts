import { expect, it, vi } from "vitest";
import { MAX_REQUESTS_PER_MINUTE } from "./budgetedLoader";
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
