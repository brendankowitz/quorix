import { createBudgetedLoader } from "./budgetedLoader";
import type { QuorixApi } from "./client";
import type { GraphView } from "./models";

/** Nodes this server process asks the API for in any minute. */
export const MAX_GRAPHS_PER_MINUTE = 20;

/**
 * Reads nodes for visitors within a budget of their own ({@link createBudgetedLoader}), because the neighbours of one
 * cost the API many reads. Over the budget it fails as the API's own limit does, with a 429.
 */
export function createGraphLoader(now?: () => number) {
  const load = createBudgetedLoader<GraphView | null>({
    perMinute: MAX_GRAPHS_PER_MINUTE,
    path: "/views/graph",
    message: "This server's graph budget is used up.",
    now,
  });

  return function graph(api: QuorixApi, node: string): Promise<GraphView | null> {
    return api.mode === "fixtures" ? api.getGraph(node) : load(node, () => api.getGraph(node));
  };
}

/** The process's one graph loader. */
export const loadGraph = createGraphLoader();
