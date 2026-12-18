import { createFixtureClient } from "./fixtureClient";
import { normaliseBaseUrl } from "./liveClient";
import { safeDecode, safeDecodeHandle } from "@/lib/routeParams";

/** Detail pages whose existence the proxy checks; the names match both the page and API paths. */
export type DetailKind = "instruments" | "theses" | "agents" | "learnings";

export type DetailRoute =
  | { readonly kind: DetailKind; readonly id: string }
  /** A detail URL whose identifier is malformed: always not found. */
  | { readonly kind: DetailKind; readonly id: null };

const DETAIL_PATH = /^\/(instruments|theses|agents|learnings)\/([^/]+)\/?$/;

/** Recognises `/instruments/NVDA` and friends; `null` for any other path. */
export function parseDetailRoute(pathname: string): DetailRoute | null {
  const match = DETAIL_PATH.exec(pathname);
  if (!match) {
    return null;
  }
  const kind = match[1] as DetailKind;
  const raw = match[2]!;
  return { kind, id: kind === "agents" ? safeDecodeHandle(raw) : safeDecode(raw) };
}

export interface ExistenceCheckerOptions {
  /** `QUORIX_API_URL`; empty or unset means fixture mode. */
  readonly apiUrl: string | undefined;
  readonly fetch?: typeof fetch;
  readonly timeoutMs?: number;
  /** How long a "found" answer is reused. */
  readonly foundTtlMs?: number;
  /** How long a "not found" answer is reused; short, so new theses and agents appear quickly. */
  readonly missingTtlMs?: number;
  readonly maxEntries?: number;
  readonly now?: () => number;
}

/**
 * Answers "does this detail page exist?" for the proxy, so a missing thesis or agent gets a real
 * HTTP 404 instead of the streamed not-found page (which Cache Components sends with status 200).
 *
 * Fixture mode looks the id up in the fixtures. Live mode sends `HEAD /v1/views/{kind}/{id}` with a
 * short timeout and treats only a `404` as missing. Any other status, a timeout or a network error
 * counts as "exists" (fail open): the page then renders and reports the real problem itself.
 * Answers are cached in memory per server process.
 */
export function createExistenceChecker(options: ExistenceCheckerOptions): (route: { kind: DetailKind; id: string }) => Promise<boolean> {
  const apiUrl = options.apiUrl?.trim() ?? "";
  const now = options.now ?? Date.now;
  const foundTtlMs = options.foundTtlMs ?? 5 * 60_000;
  const missingTtlMs = options.missingTtlMs ?? 30_000;
  const maxEntries = options.maxEntries ?? 1_000;
  const cache = new Map<string, { readonly exists: boolean; readonly until: number }>();

  if (apiUrl === "") {
    const fixtures = createFixtureClient();
    const lookups: Record<DetailKind, (id: string) => Promise<unknown>> = {
      instruments: fixtures.getInstrument,
      theses: fixtures.getThesis,
      agents: fixtures.getAgent,
      learnings: fixtures.getLearning,
    };
    return async ({ kind, id }) => (await lookups[kind](id)) !== null;
  }

  const baseUrl = normaliseBaseUrl(apiUrl);
  const doFetch = options.fetch ?? fetch;
  const timeoutMs = options.timeoutMs ?? 1_500;

  return async ({ kind, id }) => {
    const key = `${kind}/${id}`;
    const cached = cache.get(key);
    if (cached && cached.until > now()) {
      return cached.exists;
    }
    let exists: boolean;
    try {
      const response = await doFetch(`${baseUrl}/v1/views/${kind}/${encodeURIComponent(id)}`, {
        method: "HEAD",
        cache: "no-store",
        signal: AbortSignal.timeout(timeoutMs),
      });
      if (response.ok) {
        exists = true;
      } else if (response.status === 404) {
        exists = false;
      } else {
        // An error is not an answer: fail open and do not cache, so the next request asks again.
        return true;
      }
    } catch {
      return true;
    }
    cache.delete(key);
    cache.set(key, { exists, until: now() + (exists ? foundTtlMs : missingTtlMs) });
    if (cache.size > maxEntries) {
      const oldest = cache.keys().next();
      if (!oldest.done) {
        cache.delete(oldest.value);
      }
    }
    return exists;
  };
}
