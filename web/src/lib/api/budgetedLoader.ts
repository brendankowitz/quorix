import { MISS_CACHE_LIFE, VIEW_CACHE_LIFE } from "./cachePolicy";
import { QuorixApiError } from "./errors";

const MINUTE_MS = 60_000;

export interface LoaderBudget {
  /** Requests this server process sends to the API in any minute. */
  readonly perMinute: number;
  /** How many of them one visitor may cause, when the caller names the visitor. By default as many as there are. */
  readonly perVisitor?: number;
  /** The path and message of the 429 a request over the budget fails with, as the API's own limit does. */
  readonly path: string;
  readonly message: string;
  /** Which failures are repeated from memory like an answer. By default none is. */
  readonly keepsFailure?: (error: unknown) => boolean;
  readonly now?: () => number;
}

/**
 * Sends visitors' requests to the API within this process's budget. All visitors reach the API from this server's
 * one address, so without a budget a burst of requests that no page cache answers would use up the requests every
 * other page needs. A repeated key is answered from memory for as long as any view is reused (`VIEW_CACHE_LIFE`)
 * and costs nothing; a `null`, which is a miss, only for as long as any miss is (`MISS_CACHE_LIFE`).
 *
 * Both memories are bounded: only a request within the budget adds an entry to them, and each load first drops the
 * views older than one cache life and the requests older than a minute, so neither holds more than `perMinute`.
 *
 * The budget is per process: a budget shared by all of them would replace this function.
 */
export function createBudgetedLoader<T>({ perMinute, perVisitor = perMinute, path, message, keepsFailure = () => false, now = () => Date.now() }: LoaderBudget) {
  const recent = new Map<string, { readonly at: number; readonly view: Promise<T>; seconds: number }>();
  let sent: readonly { readonly at: number; readonly visitor: string | undefined }[] = [];

  return function load(key: string, read: () => Promise<T>, visitor?: string): Promise<T> {
    const at = now();
    for (const [old, entry] of recent) {
      if (at - entry.at >= entry.seconds * 1000) {
        recent.delete(old);
      }
    }
    const kept = recent.get(key);
    if (kept) {
      return kept.view;
    }

    sent = sent.filter((request) => at - request.at < MINUTE_MS);
    const spent = visitor !== undefined && sent.filter((request) => request.visitor === visitor).length >= perVisitor;
    if (spent || sent.length >= perMinute) {
      return Promise.reject(new QuorixApiError(message, 429, path));
    }
    sent = [...sent, { at, visitor }];
    const view = read();
    const entry = { at, view, seconds: VIEW_CACHE_LIFE.revalidate as number };
    recent.set(key, entry);
    view.then(
      (found) => {
        if (found === null) {
          entry.seconds = MISS_CACHE_LIFE.expire;
        }
      },
      (error: unknown) => {
        // A failure that is not kept goes, unless a later request has taken its place.
        if (!keepsFailure(error) && recent.get(key) === entry) {
          recent.delete(key);
        }
      },
    );
    return view;
  };
}
