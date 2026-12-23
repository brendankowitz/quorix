import { beforeEach, expect, it, vi } from "vitest";
import { MAX_LIST_PAGES_PER_MINUTE, MAX_LIST_PAGES_PER_VISITOR } from "@/lib/api/listPageLoader";

const read = vi.hoisted(() => vi.fn(async () => ({ items: [], appeals: [], nextCursor: null })));

const forwardedFor = vi.hoisted(() => ({ value: "" }));
const headers = vi.hoisted(() => vi.fn(async () => new Headers(forwardedFor.value === "" ? {} : { "X-Forwarded-For": forwardedFor.value })));

vi.mock("next/headers", () => ({ headers }));
vi.mock("@/lib/api", async (original) => ({
  ...(await original<object>()),
  getQuorixApi: () => ({ mode: "live", getAgents: read, getEnforcement: read, getLearnings: read, getStrategies: read }),
}));
vi.mock("@/lib/api/loaders", () => ({ loadAgents: read, loadEnforcement: read, loadLearnings: read, loadStrategies: read }));

let lists: ((cursor?: string) => Promise<unknown>)[];

// Each test gets a new process's loader, with nothing spent yet.
beforeEach(async () => {
  vi.resetModules();
  vi.clearAllMocks();
  forwardedFor.value = "";
  const { renderAgentsList } = await import("./agentsList");
  const { renderEnforcementLedger } = await import("./enforcementLedger");
  const { renderLearningsList } = await import("./learningsList");
  const { renderStrategiesList } = await import("./strategiesList");
  lists = [
    (cursor) => renderAgentsList("configured", cursor),
    (cursor) => renderEnforcementLedger("configured", cursor),
    (cursor) => renderLearningsList("configured", "/learnings", { cursor }),
    (cursor) => renderStrategiesList("configured", cursor),
  ];
});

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

it("counts a visitor by the address the ingress adds, whatever the visitor writes before it", async () => {
  for (let i = 0; i < MAX_LIST_PAGES_PER_VISITOR; i++) {
    forwardedFor.value = `198.51.100.${i}, 203.0.113.7`;
    await lists[i % lists.length]!(`page${i}`);
  }
  forwardedFor.value = "192.0.2.1, 203.0.113.7";
  await expect(lists[0]!("over")).rejects.toMatchObject({ status: 429 });

  // Another visitor is served, also when it claims to be the first one.
  forwardedFor.value = "203.0.113.7, 203.0.113.8";
  await expect(lists[0]!("over")).resolves.toBeDefined();
});

it("reads no header for a first page", async () => {
  for (const list of lists) {
    await list();
  }
  expect(headers).not.toHaveBeenCalled();
});
