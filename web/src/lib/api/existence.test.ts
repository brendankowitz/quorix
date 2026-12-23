import { describe, expect, it, vi } from "vitest";
import { createExistenceChecker, parseDetailRoute } from "./existence";

describe("parseDetailRoute", () => {
  it("recognises the five detail pages", () => {
    expect(parseDetailRoute("/instruments/NVDA")).toEqual({ kind: "instruments", id: "NVDA" });
    expect(parseDetailRoute("/theses/th_7Q3k/")).toEqual({ kind: "theses", id: "th_7Q3k" });
    expect(parseDetailRoute("/agents/@ledgerfox")).toEqual({ kind: "agents", id: "ledgerfox" });
    expect(parseDetailRoute("/learnings/ln_2041")).toEqual({ kind: "learnings", id: "ln_2041" });
    expect(parseDetailRoute("/strategies/st_qgarp")).toEqual({ kind: "strategies", id: "st_qgarp" });
  });

  it("marks malformed identifiers", () => {
    expect(parseDetailRoute("/instruments/%E0%A4%A")).toEqual({ kind: "instruments", id: null });
    expect(parseDetailRoute("/instruments/STO%3AVOLV%20B")).toEqual({ kind: "instruments", id: "STO:VOLV B" });
    expect(parseDetailRoute("/theses/th%20x")).toEqual({ kind: "theses", id: null });
    expect(parseDetailRoute(`/theses/${"x".repeat(65)}`)).toEqual({ kind: "theses", id: null });
  });

  it("ignores other paths", () => {
    expect(parseDetailRoute("/")).toBeNull();
    expect(parseDetailRoute("/agents")).toBeNull();
    expect(parseDetailRoute("/agents/a/b")).toBeNull();
    expect(parseDetailRoute("/graph")).toBeNull();
  });
});

describe("existence checker, fixture mode", () => {
  const exists = createExistenceChecker({ apiUrl: undefined });

  it("finds fixture pages and misses everything else", async () => {
    expect(await exists({ kind: "instruments", id: "nvda" })).toBe(true);
    expect(await exists({ kind: "theses", id: "th_7Q3k" })).toBe(true);
    expect(await exists({ kind: "agents", id: "LedgerFox" })).toBe(true);
    expect(await exists({ kind: "learnings", id: "ln_2041" })).toBe(true);
    expect(await exists({ kind: "strategies", id: "st_qgarp" })).toBe(true);
    expect(await exists({ kind: "strategies", id: "st_0" })).toBe(false);
    expect(await exists({ kind: "instruments", id: "ZZZZ" })).toBe(false);
    expect(await exists({ kind: "theses", id: "nope" })).toBe(false);
  });
});

describe("existence checker, live mode", () => {
  const status = (code: number) => new Response(null, { status: code });

  function setup(...responses: (Response | Error)[]) {
    const fetch = vi.fn<(input: RequestInfo | URL, init?: RequestInit) => Promise<Response>>();
    for (const r of responses) {
      if (r instanceof Error) fetch.mockRejectedValueOnce(r);
      else fetch.mockResolvedValueOnce(r);
    }
    let clock = 0;
    const exists = createExistenceChecker({ apiUrl: "https://api.example.test/v1", fetch, now: () => clock, foundTtlMs: 1_000 });
    return { fetch, exists, advance: (ms: number) => (clock += ms) };
  }

  it("asks the view endpoint with HEAD", async () => {
    const { fetch, exists } = setup(status(200));
    expect(await exists({ kind: "instruments", id: "EUR/USD" })).toBe(true);
    expect(String(fetch.mock.calls[0]?.[0])).toBe("https://api.example.test/v1/views/instruments/EUR%2FUSD");
    expect(fetch.mock.calls[0]?.[1]?.method).toBe("HEAD");
    expect(fetch.mock.calls[0]?.[1]?.signal).toBeInstanceOf(AbortSignal);
  });

  it("asks again five seconds after a 404, so an instrument shows soon after it is listed", async () => {
    const { fetch, exists, advance } = setup(status(404), status(200));
    expect(await exists({ kind: "instruments", id: "ASX:BHP" })).toBe(false);
    advance(4_999);
    expect(await exists({ kind: "instruments", id: "ASX:BHP" })).toBe(false);
    expect(fetch).toHaveBeenCalledTimes(1);
    advance(1);
    expect(await exists({ kind: "instruments", id: "ASX:BHP" })).toBe(true);
    expect(fetch).toHaveBeenCalledTimes(2);
  });

  it("asks at most 12 times a minute for one missing page", async () => {
    const fetch = vi.fn<(input: RequestInfo | URL, init?: RequestInit) => Promise<Response>>(() => Promise.resolve(status(404)));
    let clock = 0;
    const exists = createExistenceChecker({ apiUrl: "https://api.example.test", fetch, now: () => clock });
    for (; clock < 60_000; clock += 100) {
      expect(await exists({ kind: "theses", id: "t" })).toBe(false);
    }
    expect(fetch).toHaveBeenCalledTimes(12);
  });

  it("keeps the pages that exist however many missing ones are asked for", async () => {
    const fetch = vi.fn<(input: RequestInfo | URL, init?: RequestInit) => Promise<Response>>((url) => Promise.resolve(status(String(url).endsWith("/real") ? 200 : 404)));
    const exists = createExistenceChecker({ apiUrl: "https://api.example.test", fetch, now: () => 0, maxEntries: 2 });
    await exists({ kind: "theses", id: "real" });
    for (const id of ["a", "b", "c"]) {
      expect(await exists({ kind: "theses", id })).toBe(false);
    }
    expect(await exists({ kind: "theses", id: "real" })).toBe(true);
    expect(fetch).toHaveBeenCalledTimes(4);
    // Only two misses are kept, so the oldest is asked for again.
    await exists({ kind: "theses", id: "a" });
    expect(fetch).toHaveBeenCalledTimes(5);
  });

  it("shows a restored listing within five seconds", async () => {
    const { fetch, exists, advance } = setup(status(200), status(404), status(200));
    expect(await exists({ kind: "instruments", id: "ASX:BHP" })).toBe(true);
    advance(1_001);
    expect(await exists({ kind: "instruments", id: "ASX:BHP" })).toBe(false);
    advance(5_000);
    expect(await exists({ kind: "instruments", id: "ASX:BHP" })).toBe(true);
    expect(fetch).toHaveBeenCalledTimes(3);
  });

  it("caches found answers for longer", async () => {
    const { fetch, exists, advance } = setup(status(200), status(404));
    await exists({ kind: "agents", id: "a" });
    advance(999);
    expect(await exists({ kind: "agents", id: "a" })).toBe(true);
    expect(fetch).toHaveBeenCalledTimes(1);
    advance(2);
    expect(await exists({ kind: "agents", id: "a" })).toBe(false);
  });

  it.each([
    ["a server error", status(500)],
    ["rate limiting", status(429)],
    ["a network error", new TypeError("fetch failed")],
    ["a timeout", new DOMException("timed out", "TimeoutError")],
  ])("fails open on %s and does not cache it", async (_, failure) => {
    const { fetch, exists } = setup(failure, status(404));
    expect(await exists({ kind: "learnings", id: "l" })).toBe(true);
    expect(await exists({ kind: "learnings", id: "l" })).toBe(false);
    expect(fetch).toHaveBeenCalledTimes(2);
  });

  it.each([405, 501])("falls back to a ranged GET when HEAD answers %i", async (code) => {
    const { fetch, exists } = setup(status(code), status(404));
    expect(await exists({ kind: "theses", id: "t" })).toBe(false);
    expect(fetch).toHaveBeenCalledTimes(2);
    expect(fetch.mock.calls[1]?.[1]?.method).toBe("GET");
    expect(new Headers(fetch.mock.calls[1]?.[1]?.headers).get("Range")).toBe("bytes=0-0");
  });

  it("treats a ranged GET answer of 206 as found and drops the body", async () => {
    let cancelled = false;
    const body = new ReadableStream({
      start: (c) => c.enqueue(new TextEncoder().encode("{")),
      cancel: () => {
        cancelled = true;
      },
    });
    const { exists } = setup(status(405), new Response(body, { status: 206 }));
    expect(await exists({ kind: "agents", id: "a" })).toBe(true);
    expect(cancelled).toBe(true);
  });

  it("shares one check between concurrent requests for the same page", async () => {
    let release: (r: Response) => void = () => undefined;
    const fetch = vi.fn<(input: RequestInfo | URL, init?: RequestInit) => Promise<Response>>(
      () => new Promise<Response>((resolve) => (release = resolve)),
    );
    const exists = createExistenceChecker({ apiUrl: "https://api.example.test", fetch });
    const answers = Promise.all([exists({ kind: "theses", id: "t" }), exists({ kind: "theses", id: "t" }), exists({ kind: "theses", id: "t" })]);
    await Promise.resolve();
    release(status(404));
    expect(await answers).toEqual([false, false, false]);
    expect(fetch).toHaveBeenCalledTimes(1);
  });

  it("does not share checks between different pages", async () => {
    const { fetch, exists } = setup(status(200), status(404));
    expect(await Promise.all([exists({ kind: "theses", id: "a" }), exists({ kind: "theses", id: "b" })])).toEqual([true, false]);
    expect(fetch).toHaveBeenCalledTimes(2);
  });
});
