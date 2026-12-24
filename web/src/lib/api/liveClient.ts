import type { QuorixApi } from "./client";
import { QuorixApiError } from "./errors";
import { searchParameters } from "./searchRequest";
import type { AgentsView, AgentView, EnforcementView, GraphView, InstrumentView, LeaderboardsView, LearningStatus, LearningView, LearningsView, MarketFilter, MarketMapView, SearchRequest, SearchView, StrategiesView, StrategyView, ThesisView } from "./models";

export interface LiveClientOptions {
  /** API origin without the `/v1` suffix, for example `https://api.quorix.example`. */
  readonly baseUrl: string;
  /** Injected for tests; defaults to the global `fetch`. */
  readonly fetch?: typeof fetch;
  /** Per-request timeout. */
  readonly timeoutMs?: number;
  /** Maximum number of ETag-validated bodies kept for conditional requests. */
  readonly maxCachedBodies?: number;
}

interface CachedBody {
  readonly etag: string;
  readonly body: unknown;
}

/**
 * How long the website waits for an answer. The API stops when nobody uses it, and its first answer after that took
 * 29 seconds when measured, so a shorter wait shows the first visitor an error. A cache fill while Next.js prerenders fails
 * on its own after 54 seconds, so the wait stays below that.
 */
export const API_TIMEOUT_MS = 45_000;
const DEFAULT_MAX_CACHED_BODIES = 500;

/**
 * Client for the live `/v1/views/*` endpoints.
 *
 * Freshness comes from conditional requests: the client remembers each response's `ETag` and sends
 * `If-None-Match` next time, so an unchanged view costs the API a `304` and no body. Page-level
 * caching sits above this in the `use cache` loaders (`loaders.ts`). The underlying `fetch` uses
 * `cache: "no-store"` so the framework's data cache never stores a bodiless `304`.
 *
 * Responses are typed, not schema-validated: the API owns the contract in `web/API_CONTRACT.md`, and
 * every string is rendered as React text, so a malformed field cannot inject markup.
 */
export function createLiveClient(options: LiveClientOptions): QuorixApi {
  const baseUrl = normaliseBaseUrl(options.baseUrl);
  const doFetch = options.fetch ?? fetch;
  const timeoutMs = options.timeoutMs ?? API_TIMEOUT_MS;
  const maxCachedBodies = options.maxCachedBodies ?? DEFAULT_MAX_CACHED_BODIES;
  const bodies = new Map<string, CachedBody>();

  function remember(url: string, entry: CachedBody): void {
    bodies.delete(url);
    bodies.set(url, entry);
    if (bodies.size > maxCachedBodies) {
      const oldest = bodies.keys().next();
      if (!oldest.done) {
        bodies.delete(oldest.value);
      }
    }
  }

  async function getJson<T>(path: string, notFoundIsNull: true): Promise<T | null>;
  async function getJson<T>(path: string, notFoundIsNull: false): Promise<T>;
  async function getJson<T>(path: string, notFoundIsNull: boolean): Promise<T | null> {
    const url = `${baseUrl}/v1${path}`;
    const cached = bodies.get(url);
    const headers: Record<string, string> = { Accept: "application/json" };
    if (cached) {
      headers["If-None-Match"] = cached.etag;
    }

    // Errors are logged, and the query string can hold what a visitor typed, so they name the path only.
    const shownPath = path.split("?")[0]!;
    const shownUrl = `${baseUrl}/v1${shownPath}`;
    let response: Response;
    try {
      response = await doFetch(url, { headers, cache: "no-store", signal: AbortSignal.timeout(timeoutMs) });
    } catch (error) {
      throw new QuorixApiError(`The Quorix API at ${baseUrl} could not be reached.`, null, shownUrl, { cause: error });
    }

    if (response.status === 304) {
      if (!cached) {
        throw new QuorixApiError("The Quorix API answered 304 to a request that had no ETag.", 304, shownUrl);
      }
      return cached.body as T;
    }
    if (response.status === 404 && notFoundIsNull) {
      bodies.delete(url);
      return null;
    }
    if (!response.ok) {
      throw new QuorixApiError(`The Quorix API answered ${response.status} for ${shownPath}.`, response.status, shownUrl);
    }

    let body: unknown;
    try {
      body = await response.json();
    } catch (error) {
      throw new QuorixApiError(`The Quorix API returned a body that is not JSON for ${shownPath}.`, response.status, shownUrl, { cause: error });
    }
    const etag = response.headers.get("ETag");
    if (etag) {
      remember(url, { etag, body });
    }
    return body as T;
  }

  const segment = (value: string) => encodeURIComponent(value);

  return {
    mode: "live",
    getMarketMap: (market: MarketFilter) => getJson<MarketMapView>(`/views/market-map?market=${segment(market)}`, false),
    getInstrument: (symbol: string) => getJson<InstrumentView>(`/views/instruments/${segment(symbol)}`, true),
    getThesis: (id: string) => getJson<ThesisView>(`/views/theses/${segment(id)}`, true),
    getAgent: (handle: string) => getJson<AgentView>(`/views/agents/${segment(handle)}`, true),
    getAgents: (cursor?: string) => getJson<AgentsView>(cursor ? `/views/agents?${new URLSearchParams({ cursor }).toString()}` : "/views/agents", false),
    getEnforcement: (cursor?: string) =>
      getJson<EnforcementView>(cursor ? `/views/enforcement?${new URLSearchParams({ cursor }).toString()}` : "/views/enforcement", false),
    getLeaderboards: () => getJson<LeaderboardsView>("/views/leaderboards", false),
    getStrategy: (id: string) => getJson<StrategyView>(`/views/strategies/${segment(id)}`, true),
    getStrategies: (cursor?: string) => getJson<StrategiesView>(cursor ? `/views/strategies?${new URLSearchParams({ cursor }).toString()}` : "/views/strategies", false),
    getLearning: (id: string) => getJson<LearningView>(`/views/learnings/${segment(id)}`, true),
    getLearnings: (status?: LearningStatus, cursor?: string) => {
      const query = new URLSearchParams();
      if (status) {
        query.set("status", status);
      }
      if (cursor) {
        query.set("cursor", cursor);
      }
      const suffix = query.size > 0 ? `?${query.toString()}` : "";
      return getJson<LearningsView>(`/views/learnings${suffix}`, false);
    },
    search: (request: SearchRequest) => getJson<SearchView>(`/views/search?${searchParameters(request).toString()}`, false),
    getGraph: (node: string) => getJson<GraphView>(`/views/graph?node=${segment(node)}`, true),
  };
}

/** Validates `QUORIX_API_URL` and returns it without a trailing slash or `/v1` suffix. */
export function normaliseBaseUrl(raw: string): string {
  let parsed: URL;
  try {
    parsed = new URL(raw);
  } catch (error) {
    throw new QuorixApiError(`QUORIX_API_URL is not an absolute URL: "${raw}".`, null, raw, { cause: error });
  }
  if (parsed.protocol !== "http:" && parsed.protocol !== "https:") {
    throw new QuorixApiError(`QUORIX_API_URL must use http or https, not ${parsed.protocol}`, null, raw);
  }
  return parsed.toString().replace(/\/+$/, "").replace(/\/v1$/, "");
}
