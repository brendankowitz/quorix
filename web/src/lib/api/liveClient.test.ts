import { describe, expect, it, vi } from "vitest";
import { QuorixApiError } from "./errors";
import { getQuorixApi } from "./index";
import { createLiveClient } from "./liveClient";

type FetchArgs = [input: RequestInfo | URL, init?: RequestInit];

function json(body: unknown, init: { status?: number; etag?: string } = {}): Response {
  const headers = new Headers({ "Content-Type": "application/json" });
  if (init.etag) {
    headers.set("ETag", init.etag);
  }
  return new Response(JSON.stringify(body), { status: init.status ?? 200, headers });
}

function mockFetch(...responses: (Response | Error)[]) {
  const fn = vi.fn<(...args: FetchArgs) => Promise<Response>>();
  for (const r of responses) {
    if (r instanceof Error) {
      fn.mockRejectedValueOnce(r);
    } else {
      fn.mockResolvedValueOnce(r);
    }
  }
  return fn;
}

const headerOf = (call: FetchArgs | undefined, name: string) => new Headers(call?.[1]?.headers).get(name);

describe("live client", () => {
  it("is chosen when QUORIX_API_URL is set", () => {
    expect(getQuorixApi("configured", { QUORIX_API_URL: "https://api.example.test" }).mode).toBe("live");
  });

  it("calls the versioned view endpoints with encoded path segments", async () => {
    const fetch = mockFetch(json({ id: "th_7Q3k" }), json({ tiles: [] }), json({}), json({}), json({}));
    const api = createLiveClient({ baseUrl: "https://api.example.test/", fetch });
    await api.getThesis("th_7Q3k");
    await api.getMarketMap("crypto");
    await api.getInstrument("EUR/USD");
    await api.getAgent("ledgerfox");
    await api.getLearning("ln_2041");
    expect(fetch.mock.calls.map((c) => String(c[0]))).toEqual([
      "https://api.example.test/v1/views/theses/th_7Q3k",
      "https://api.example.test/v1/views/market-map?market=crypto",
      "https://api.example.test/v1/views/instruments/EUR%2FUSD",
      "https://api.example.test/v1/views/agents/ledgerfox",
      "https://api.example.test/v1/views/learnings/ln_2041",
    ]);
    expect(headerOf(fetch.mock.calls[0], "Accept")).toBe("application/json");
    expect(fetch.mock.calls[0]?.[1]?.cache).toBe("no-store");
  });

  it("sends a search with its words encoded and only the filters that are set", async () => {
    const fetch = mockFetch(json({}), json({}));
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch });
    await api.search({ query: "gross & net", type: "thesis", context: "sector:energy", cursor: "abc" });
    await api.search({ query: "nvda" });
    expect(fetch.mock.calls.map((c) => String(c[0]))).toEqual([
      "https://api.example.test/v1/views/search?q=gross+%26+net&type=thesis&context=sector%3Aenergy&cursor=abc",
      "https://api.example.test/v1/views/search?q=nvda",
    ]);
  });

  it("asks for a graph node by its ID, and reads a missing one as null", async () => {
    const fetch = mockFetch(json({ centre: {} }), json({}, { status: 404 }));
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch });
    await api.getGraph("th_1");
    expect(await api.getGraph("th_2")).toBeNull();
    expect(fetch.mock.calls.map((c) => String(c[0]))).toEqual(["https://api.example.test/v1/views/graph?node=th_1", "https://api.example.test/v1/views/graph?node=th_2"]);
  });

  it.each([
    ["an error status", async () => json({}, { status: 500 })],
    ["a refusal", async () => json({}, { status: 400 })],
    ["a body that is not JSON", async () => new Response("<html>", { status: 200 })],
    ["an unasked 304", async () => new Response(null, { status: 304 })],
    ["no answer", async () => Promise.reject(new TypeError("fetch failed"))],
  ])("keeps the visitor's words out of the error for %s", async (_, answer) => {
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch: vi.fn(answer) });
    const error: unknown = await api.search({ query: "privatewords", agent: "someone" }).catch((e: unknown) => e);
    expect(error).toMatchObject({ url: "https://api.example.test/v1/views/search" });
    expect((error as Error).message).not.toMatch(/privatewords|someone|\?/);
  });

  it("reads the agents directory, with and without a cursor", async () => {
    const fetch = mockFetch(json({ items: [], nextCursor: null }), json({ items: [], nextCursor: null }));
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch });
    await api.getAgents();
    await api.getAgents("a_b-1");
    expect(fetch.mock.calls.map((c) => String(c[0]))).toEqual(["https://api.example.test/v1/views/agents", "https://api.example.test/v1/views/agents?cursor=a_b-1"]);
  });

  it("reads the leaderboards, whose absence is a failure and not a missing page", async () => {
    const fetch = mockFetch(json({ computedAt: null }), json({}, { status: 404 }));
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch });
    expect(await api.getLeaderboards()).toEqual({ computedAt: null });
    expect(String(fetch.mock.calls[0]?.[0])).toBe("https://api.example.test/v1/views/leaderboards");
    await expect(api.getLeaderboards()).rejects.toMatchObject({ name: "QuorixApiError", status: 404 });
  });

  it("reads the strategies list, with and without a cursor, and one strategy", async () => {
    const fetch = mockFetch(json({ items: [], nextCursor: null }), json({ items: [], nextCursor: null }), new Response(null, { status: 404 }));
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch });
    await api.getStrategies();
    await api.getStrategies("a_b-1");
    expect(await api.getStrategy("st_1")).toBeNull();
    expect(fetch.mock.calls.map((c) => String(c[0]))).toEqual([
      "https://api.example.test/v1/views/strategies",
      "https://api.example.test/v1/views/strategies?cursor=a_b-1",
      "https://api.example.test/v1/views/strategies/st_1",
    ]);
  });

  it("accepts a base URL that already ends in /v1", async () => {
    const fetch = mockFetch(json({}));
    await createLiveClient({ baseUrl: "https://api.example.test/v1/", fetch }).getThesis("x");
    expect(String(fetch.mock.calls[0]?.[0])).toBe("https://api.example.test/v1/views/theses/x");
  });

  it("rejects base URLs that are not absolute http(s)", () => {
    expect(() => createLiveClient({ baseUrl: "api.example.test" })).toThrow(QuorixApiError);
    expect(() => createLiveClient({ baseUrl: "file:///etc/passwd" })).toThrow(/http or https/);
  });

  it("revalidates with If-None-Match and serves the cached body on 304", async () => {
    const body = { id: "th_7Q3k", version: 3 };
    const fetch = mockFetch(json(body, { etag: '"v3"' }), new Response(null, { status: 304 }));
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch });

    expect(await api.getThesis("th_7Q3k")).toEqual(body);
    expect(headerOf(fetch.mock.calls[0], "If-None-Match")).toBeNull();

    expect(await api.getThesis("th_7Q3k")).toEqual(body);
    expect(headerOf(fetch.mock.calls[1], "If-None-Match")).toBe('"v3"');
  });

  it("replaces the cached body when the ETag changes", async () => {
    const fetch = mockFetch(json({ version: 3 }, { etag: '"v3"' }), json({ version: 4 }, { etag: '"v4"' }), new Response(null, { status: 304 }));
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch });
    await api.getThesis("t");
    expect(await api.getThesis("t")).toEqual({ version: 4 });
    expect(await api.getThesis("t")).toEqual({ version: 4 });
    expect(headerOf(fetch.mock.calls[2], "If-None-Match")).toBe('"v4"');
  });

  it("evicts the oldest bodies beyond the cache limit", async () => {
    const fetch = mockFetch(json({ a: 1 }, { etag: '"a"' }), json({ b: 1 }, { etag: '"b"' }), json({ a: 2 }));
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch, maxCachedBodies: 1 });
    await api.getThesis("a");
    await api.getThesis("b");
    await api.getThesis("a");
    expect(headerOf(fetch.mock.calls[2], "If-None-Match")).toBeNull();
  });

  it("treats 304 without a cached body as a protocol error", async () => {
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch: mockFetch(new Response(null, { status: 304 })) });
    await expect(api.getThesis("t")).rejects.toMatchObject({ status: 304 });
  });

  it("returns null on 404 for detail views and forgets the cached body", async () => {
    const fetch = mockFetch(json({ id: "t" }, { etag: '"1"' }), new Response("gone", { status: 404 }), new Response("gone", { status: 404 }));
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch });
    await api.getThesis("t");
    expect(await api.getThesis("t")).toBeNull();
    await api.getThesis("t");
    expect(headerOf(fetch.mock.calls[2], "If-None-Match")).toBeNull();
  });

  it("throws on 404 for the market map, which always exists", async () => {
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch: mockFetch(new Response("", { status: 404 })) });
    await expect(api.getMarketMap("all")).rejects.toMatchObject({ name: "QuorixApiError", status: 404 });
  });

  it("throws a typed error on server errors", async () => {
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch: mockFetch(new Response("boom", { status: 500 })) });
    const error = await api.getAgent("ledgerfox").catch((e: unknown) => e);
    expect(error).toBeInstanceOf(QuorixApiError);
    expect(error).toMatchObject({ status: 500, url: "https://api.example.test/v1/views/agents/ledgerfox" });
  });

  it("wraps network failures and keeps the cause", async () => {
    const cause = new TypeError("fetch failed");
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch: mockFetch(cause) });
    const error = await api.getThesis("t").catch((e: unknown) => e);
    expect(error).toBeInstanceOf(QuorixApiError);
    expect(error).toMatchObject({ status: null, cause });
  });

  it("throws when the body is not JSON", async () => {
    const api = createLiveClient({ baseUrl: "https://api.example.test", fetch: mockFetch(new Response("<html>", { status: 200 })) });
    await expect(api.getThesis("t")).rejects.toThrow(/not JSON/);
  });

  it("passes an abort signal so a hung API cannot stall a render", async () => {
    const fetch = mockFetch(json({}));
    await createLiveClient({ baseUrl: "https://api.example.test", fetch, timeoutMs: 50 }).getThesis("t");
    expect(fetch.mock.calls[0]?.[1]?.signal).toBeInstanceOf(AbortSignal);
  });

  it("waits longer than the API takes to start after a quiet spell, and less than Next.js allows a cache fill", async () => {
    const timeout = vi.spyOn(AbortSignal, "timeout");
    try {
      await createLiveClient({ baseUrl: "https://api.example.test", fetch: mockFetch(json({})) }).getThesis("t");
      expect(timeout.mock.calls[0]?.[0]).toBeGreaterThan(30_000);
      expect(timeout.mock.calls[0]?.[0]).toBeLessThan(54_000);
    } finally {
      timeout.mockRestore();
    }
  });
});
