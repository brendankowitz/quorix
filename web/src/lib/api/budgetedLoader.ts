import { MISS_CACHE_LIFE, VIEW_CACHE_LIFE } from "./cachePolicy";
import type { QuorixApi } from "./client";
import { QuorixApiError } from "./errors";

/** Requests of one kind this server process sends to the API in any minute. */
export const MAX_REQUESTS_PER_MINUTE = 20;

const MINUTE_MS = 60_000;

/**
 * Loads a costly view for visitors within this process's budget. Such a view costs the API more than a page does, and
 * all visitors reach the API from this server's one address, so without a budget a burst of them would use up the
 * requests every other page needs. A repeated request is answered from memory for as long as any view is reused
 * (`VIEW_CACHE_LIFE`), or for as long as a miss is (`MISS_CACHE_LIFE`) when there was nothing, and costs nothing. Over the budget it fails as the API's own limit does, with a 429.
 *
 * The budget is per process and per loader: a budget shared by all of them would replace this function.
 */
export function createBudgetedLoader<TRequest, TView>(
  path: string,
  keyOf: (request: TRequest) => string,
  load: (api: QuorixApi, request: TRequest) => Promise<TView>,
  now: () => number = () => Date.now(),
) {
  const recent = new Map<string, { readonly at: number; readonly view: Promise<TView>; seconds: number }>();
  let sent: readonly number[] = [];

  return function loadWithinBudget(api: QuorixApi, request: TRequest): Promise<TView> {
    if (api.mode === "fixtures") {
      return load(api, request);
    }
    const at = now();
    for (const [key, entry] of recent) {
      if (at - entry.at >= entry.seconds * 1000) {
        recent.delete(key);
      }
    }
    const key = keyOf(request);
    const kept = recent.get(key);
    if (kept) {
      return kept.view;
    }

    sent = sent.filter((time) => at - time < MINUTE_MS);
    if (sent.length >= MAX_REQUESTS_PER_MINUTE) {
      return Promise.reject(new QuorixApiError("This server's budget for this view is used up.", 429, path));
    }
    sent = [...sent, at];
    const view = load(api, request);
    const entry = { at, view, seconds: VIEW_CACHE_LIFE.revalidate as number };
    recent.set(key, entry);
    view.then(
      (found) => {
        if (found === null) {
          entry.seconds = MISS_CACHE_LIFE.expire;
        }
      },
      () => {
        // A failure is not kept, unless a later request has taken its place.
        if (recent.get(key) === entry) {
          recent.delete(key);
        }
      },
    );
    return view;
  };
}
