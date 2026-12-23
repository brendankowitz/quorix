import { createBudgetedLoader } from "./budgetedLoader";
import type { QuorixApi } from "./client";
import type { SearchRequest, SearchView } from "./models";
import { searchParameters } from "./searchRequest";

/** Searches this server process sends to the API in any minute. */
export const MAX_SEARCHES_PER_MINUTE = 20;

/**
 * Runs searches for visitors within a budget of their own ({@link createBudgetedLoader}), because a search costs the
 * API more than a page does. Over the budget it fails as the API's own limit does, with a 429.
 */
export function createSearchLoader(now?: () => number) {
  const load = createBudgetedLoader<SearchView>({
    perMinute: MAX_SEARCHES_PER_MINUTE,
    path: "/views/search",
    message: "This server's search budget is used up.",
    now,
  });

  return function search(api: QuorixApi, request: SearchRequest): Promise<SearchView> {
    return api.mode === "fixtures" ? api.search(request) : load(searchParameters(request).toString(), () => api.search(request));
  };
}

/** The process's one search loader. */
export const loadSearch = createSearchLoader();
