import { expect, it, vi } from "vitest";
import { MAX_LIST_PAGES_PER_MINUTE } from "@/lib/api/listPageLoader";

const read = vi.hoisted(() => vi.fn(async () => ({ items: [], appeals: [], nextCursor: null })));

vi.mock("@/lib/api", async (original) => ({
  ...(await original<object>()),
  getQuorixApi: () => ({ mode: "live", getAgents: read, getEnforcement: read, getLearnings: read, getStrategies: read }),
}));
vi.mock("@/lib/api/loaders", () => ({ loadAgents: read, loadEnforcement: read, loadLearnings: read, loadStrategies: read }));

const { renderAgentsList } = await import("./agentsList");
const { renderEnforcementLedger } = await import("./enforcementLedger");
const { renderLearningsList } = await import("./learningsList");
const { renderStrategiesList } = await import("./strategiesList");

const lists = [
  (cursor?: string) => renderAgentsList("configured", cursor),
  (cursor?: string) => renderEnforcementLedger("configured", cursor),
  (cursor?: string) => renderLearningsList("configured", "/learnings", { cursor }),
  (cursor?: string) => renderStrategiesList("configured", cursor),
];

it("spends one budget on the later pages of the four lists, and none on their first pages", async () => {
  for (let i = 0; i < MAX_LIST_PAGES_PER_MINUTE; i++) {
    await lists[i % lists.length]!(`page${i}`);
  }
  expect(read).toHaveBeenCalledTimes(MAX_LIST_PAGES_PER_MINUTE);

  for (const list of lists) {
    await expect(list("over")).rejects.toMatchObject({ status: 429 });
  }
  expect(read).toHaveBeenCalledTimes(MAX_LIST_PAGES_PER_MINUTE);

  for (const list of lists) {
    await list();
  }
  expect(read).toHaveBeenCalledTimes(MAX_LIST_PAGES_PER_MINUTE + lists.length);
});
