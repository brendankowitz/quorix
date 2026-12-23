import { createBudgetedLoader } from "./budgetedLoader";
import type { GraphView } from "./models";

/** The process's one graph loader: a node's neighbours take many reads, so it has a budget (`createBudgetedLoader`). */
export const loadGraph = createBudgetedLoader<string, GraphView | null>("/views/graph", (node) => node, (api, node) => api.getGraph(node));
