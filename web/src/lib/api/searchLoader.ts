import { VIEW_CACHE_LIFE } from "./cachePolicy";
import type { QuorixApi } from "./client";
import { QuorixApiError } from "./errors";
import type { SearchRequest, SearchView } from "./models";
import { searchParameters } from "./searchRequest";

/** Searches this server process sends to the API in any minute. */
export const MAX_SEARCHES_PER_MINUTE = 20;

const MINUTE_MS = 60_000;

/**
 * Runs searches for visitors within this process's budget. A search costs the API more than a page does, and all
 * visitors reach the API from this server's one address, so without a budget a burst of searches would use up the
 * requests every other page needs. A repeated search is answered from memory for as long as any view is reused
 * (`VIEW_CACHE_LIFE`) and costs nothing. Over the budget it fails as the API's own limit does, with a 429.
 *
 * The budget is per process: a budget shared by all of them would replace this function.
 */
export function createSearchLoader(now: () => number = () => Date.now()) {
  const recent = new Map<string, { readonly at: number; readonly view: Promise<SearchView> }>();
  let sent: readonly number[] = [];

  return function search(api: QuorixApi, request: SearchRequest): Promise<SearchView> {
    if (api.mode === "fixtures") {
      return api.search(request);
    }
    const at = now();
    for (const [key, entry] of recent) {
      if (at - entry.at >= VIEW_CACHE_LIFE.revalidate * 1000) {
        recent.delete(key);
      }
    }
    const key = searchParameters(request).toString();
    const kept = recent.get(key);
    if (kept) {
      return kept.view;
    }

    sent = sent.filter((time) => at - time < MINUTE_MS);
    if (sent.length >= MAX_SEARCHES_PER_MINUTE) {
      return Promise.reject(new QuorixApiError("This server's search budget is used up.", 429, "/views/search"));
    }
    sent = [...sent, at];
    const view = api.search(request);
    const entry = { at, view };
    recent.set(key, entry);
    view.catch(() => {
      // A failure is not kept, unless a later search has taken its place.
      if (recent.get(key) === entry) {
        recent.delete(key);
      }
    });
    return view;
  };
}

/** The process's one search loader. */
export const loadSearch = createSearchLoader();
