import { visitorKey } from "@/lib/visitorNetwork";
import { createBudgetedLoader } from "./budgetedLoader";
import type { QuorixApi } from "./client";
import type { GraphView } from "./models";

/** Nodes this server process asks the API for in any minute. */
export const MAX_GRAPHS_PER_MINUTE = 20;

/** How many of them one visitor may ask for, so that one alone cannot use up everyone's. */
export const MAX_GRAPHS_PER_VISITOR = 8;

/**
 * Reads nodes for visitors within a budget of their own ({@link createBudgetedLoader}), because the neighbours of one
 * cost the API many reads. Over the budget it, or over one visitor's share, it fails as the API's own limit does, with a 429.
 */
export function createGraphLoader(visitor: () => Promise<string | undefined>, now?: () => number) {
  const load = createBudgetedLoader<GraphView | null>({
    perMinute: MAX_GRAPHS_PER_MINUTE,
    perVisitor: MAX_GRAPHS_PER_VISITOR,
    path: "/views/graph",
    message: "This server's graph budget is used up.",
    now,
  });

  return async function graph(api: QuorixApi, node: string): Promise<GraphView | null> {
    return api.mode === "fixtures" ? api.getGraph(node) : load(node, () => api.getGraph(node), await visitor());
  };
}

/** The process's one graph loader. */
export const loadGraph = createGraphLoader(visitorKey);
