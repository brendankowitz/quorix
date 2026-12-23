import { createFixtureClient } from "./fixtureClient";
import { normaliseBaseUrl } from "./liveClient";
import { safeDecode, safeDecodeHandle, safeDecodeSymbol } from "@/lib/routeParams";

/** Detail pages whose existence the proxy checks; the names match both the page and API paths. */
export type DetailKind = "instruments" | "theses" | "agents" | "learnings" | "strategies";

export type DetailRoute =
  | { readonly kind: DetailKind; readonly id: string }
  /** A detail URL whose identifier is malformed: always not found. */
  | { readonly kind: DetailKind; readonly id: null };

const DETAIL_PATH = /^\/(instruments|theses|agents|learnings|strategies)\/([^/]+)\/?$/;

/** Recognises `/instruments/NVDA` and friends; `null` for any other path. */
export function parseDetailRoute(pathname: string): DetailRoute | null {
  const match = DETAIL_PATH.exec(pathname);
  if (!match) {
    return null;
  }
  const kind = match[1] as DetailKind;
  const raw = match[2]!;
  const decode = kind === "agents" ? safeDecodeHandle : kind === "instruments" ? safeDecodeSymbol : safeDecode;
  return { kind, id: decode(raw) };
}

export interface ExistenceCheckerOptions {
  /** `QUORIX_API_URL`; empty or unset means fixture mode. */
  readonly apiUrl: string | undefined;
  readonly fetch?: typeof fetch;
  readonly timeoutMs?: number;
  /** How long a "found" answer is reused. */
  readonly foundTtlMs?: number;
  /** How long a "not found" answer is reused. */
  readonly missingTtlMs?: number;
  readonly maxEntries?: number;
  readonly now?: () => number;
}

/**
 * Answers "does this detail page exist?" for the proxy, so a missing thesis or agent gets a real
 * HTTP 404 instead of the streamed not-found page (which Cache Components sends with status 200).
 *
 * Fixture mode looks the id up in the fixtures. Live mode sends `HEAD /v1/views/{kind}/{id}` with a
 * short timeout (falling back to a one-byte ranged `GET` if the API answers `405` or `501` to `HEAD`)
 * and treats only a `404` as missing. Concurrent checks for the same page share one request. Any other status, a timeout or a network error
 * counts as "exists" (fail open): the page then renders and reports the real problem itself.
 * Answers are kept in memory per server process: "found" for minutes, "not found" for five seconds only,
 * because a page may be published, listed or restored at any moment. So one missing address, however often
 * it is asked for, costs at most 12 of the 60 requests a minute the API allows this server. The two are kept
 * apart, so that a flood of missing addresses does not push out the pages that exist.
 */
export function createExistenceChecker(options: ExistenceCheckerOptions): (route: { kind: DetailKind; id: string }) => Promise<boolean> {
  const apiUrl = options.apiUrl?.trim() ?? "";
  const now = options.now ?? Date.now;
  const foundTtlMs = options.foundTtlMs ?? 5 * 60_000;
  const missingTtlMs = options.missingTtlMs ?? 5_000;
  const maxEntries = options.maxEntries ?? 1_000;
  /** Until when each page counts as found, and as missing. */
  const found = new Map<string, number>();
  const missing = new Map<string, number>();

  if (apiUrl === "") {
    const fixtures = createFixtureClient();
    const lookups: Record<DetailKind, (id: string) => Promise<unknown>> = {
      instruments: fixtures.getInstrument,
      theses: fixtures.getThesis,
      agents: fixtures.getAgent,
      learnings: fixtures.getLearning,
      strategies: fixtures.getStrategy,
    };
    return async ({ kind, id }) => (await lookups[kind](id)) !== null;
  }

  const baseUrl = normaliseBaseUrl(apiUrl);
  const doFetch = options.fetch ?? fetch;
  const timeoutMs = options.timeoutMs ?? 1_500;

  const inFlight = new Map<string, Promise<boolean>>();

  /** `true` or `false` when the API answered, `null` when it did not (error status, timeout, network). */
  async function ask(url: string): Promise<boolean | null> {
    const signal = AbortSignal.timeout(timeoutMs);
    try {
      let response = await doFetch(url, { method: "HEAD", cache: "no-store", signal });
      if (response.status === 405 || response.status === 501) {
        // The API does not map HEAD: ask for one byte and drop the body unread.
        response = await doFetch(url, { method: "GET", headers: { Range: "bytes=0-0" }, cache: "no-store", signal });
        await response.body?.cancel().catch(() => undefined);
      }
      if (response.ok) {
        return true;
      }
      return response.status === 404 ? false : null;
    } catch {
      return null;
    }
  }

  async function check(key: string, url: string): Promise<boolean> {
    const exists = await ask(url);
    if (exists === null) {
      // An error is not an answer: fail open and do not cache, so the next request asks again.
      return true;
    }
    found.delete(key);
    missing.delete(key);
    const answers = exists ? found : missing;
    answers.set(key, now() + (exists ? foundTtlMs : missingTtlMs));
    if (answers.size > maxEntries) {
      const oldest = answers.keys().next();
      if (!oldest.done) {
        answers.delete(oldest.value);
      }
    }
    return exists;
  }

  return ({ kind, id }) => {
    const key = `${kind}/${id}`;
    if ((found.get(key) ?? 0) > now()) {
      return Promise.resolve(true);
    }
    if ((missing.get(key) ?? 0) > now()) {
      return Promise.resolve(false);
    }
    // Concurrent requests for the same page share one check.
    let pending = inFlight.get(key);
    if (!pending) {
      pending = check(key, `${baseUrl}/v1/views/${kind}/${encodeURIComponent(id)}`).finally(() => inFlight.delete(key));
      inFlight.set(key, pending);
    }
    return pending;
  };
}
