import { createBudgetedLoader, MAX_REQUESTS_PER_MINUTE } from "./budgetedLoader";
import type { SearchRequest, SearchView } from "./models";
import { searchParameters } from "./searchRequest";

/** Searches this server process sends to the API in any minute. */
export const MAX_SEARCHES_PER_MINUTE = MAX_REQUESTS_PER_MINUTE;

/** Runs searches within this process's budget (`createBudgetedLoader`). */
export const createSearchLoader = (now?: () => number) =>
  createBudgetedLoader<SearchRequest, SearchView>("/views/search", (request) => searchParameters(request).toString(), (api, request) => api.search(request), now);

/** The process's one search loader. */
export const loadSearch = createSearchLoader();
