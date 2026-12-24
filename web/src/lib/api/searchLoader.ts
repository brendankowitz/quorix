import { visitorKey } from "@/lib/visitorNetwork";
import { createBudgetedLoader } from "./budgetedLoader";
import type { QuorixApi } from "./client";
import type { SearchRequest, SearchView } from "./models";
import { searchParameters } from "./searchRequest";

/** Searches this server process sends to the API in any minute. */
export const MAX_SEARCHES_PER_MINUTE = 20;

/** How many of them one visitor may ask for, so that one alone cannot use up everyone's. */
export const MAX_SEARCHES_PER_VISITOR = 8;

/**
 * Runs searches for visitors within a budget of their own ({@link createBudgetedLoader}), because a search costs the
 * API more than a page does. Over the budget it, or over one visitor's share, it fails as the API's own limit does, with a 429.
 */
export function createSearchLoader(visitor: () => Promise<string | undefined>, now?: () => number) {
  const load = createBudgetedLoader<SearchView>({
    perMinute: MAX_SEARCHES_PER_MINUTE,
    perVisitor: MAX_SEARCHES_PER_VISITOR,
    path: "/views/search",
    message: "This server's search budget is used up.",
    now,
  });

  return async function search(api: QuorixApi, request: SearchRequest): Promise<SearchView> {
    return api.mode === "fixtures" ? api.search(request) : load(searchParameters(request).toString(), () => api.search(request), await visitor());
  };
}

/** The process's one search loader. */
export const loadSearch = createSearchLoader(visitorKey);
