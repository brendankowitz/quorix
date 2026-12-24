import { NextRequest } from "next/server";
import { afterEach, describe, expect, it, vi } from "vitest";
import { unstable_doesMiddlewareMatch as doesProxyMatch } from "next/experimental/testing/server";
import { MAX_PAGES_PER_VISITOR } from "@/lib/visitorLimit";
import { config, proxy } from "./proxy";

const request = (path: string) => new NextRequest(new URL(path, "http://localhost:3000"));
const rewriteTarget = (response: Response) => response.headers.get("x-middleware-rewrite");

describe("proxy", () => {
  afterEach(() => {
    vi.unstubAllEnvs();
    vi.unstubAllGlobals();
  });

  const runsOn = (url: string, headers?: Record<string, string>) => doesProxyMatch({ config, nextConfig: {}, url, headers: { ...headers } });
  const live = ["/", "/?market=asx", "/agents", "/learnings", "/strategies", "/leaderboards", "/enforcement-ledger", "/graph", "/search?q=x", "/rules"];
  const details = ["/instruments/NVDA", "/theses/th_1", "/agents/x", "/learnings/ln_1", "/strategies/st_1"];

  it("runs on the live pages that read the API, the sample detail pages and the owner pages, and on no other", () => {
    for (const url of [...live, ...details, ...details.map((path) => `/sample${path}`), "/claim/x", "/account", "/moderation"]) {
      expect(runsOn(url), url).toBe(true);
    }
    for (const url of ["/sample", "/sample/agents", "/sample/rules", "/methodology", "/skill.md", "/instruments", "/agents/x/y", "/_next/static/x.js"]) {
      expect(runsOn(url), url).toBe(false);
    }
  });

  it("leaves out only a link the browser prefetches, which has all three headers", () => {
    const prefetch = { rsc: "1", "next-router-prefetch": "1", "next-router-segment-prefetch": "/_tree" };
    for (const url of [...live, ...details]) {
      expect(runsOn(url, prefetch), url).toBe(false);
      for (const header of Object.keys(prefetch)) {
        const rest = Object.fromEntries(Object.entries(prefetch).filter(([name]) => name !== header));
        expect(runsOn(url, rest), `${url} without ${header}`).toBe(true);
      }
      // A prefetch that runs the page, and so reads the API.
      expect(runsOn(url, { ...prefetch, "next-router-prefetch": "2" }), url).toBe(true);
    }
  });

  it("refuses one visitor over the limit, with the time to wait and without asking the API, while another still reads", async () => {
    vi.stubEnv("QUORIX_API_URL", "http://api.example.test");
    const fetch = vi.fn(async () => new Response(null, { status: 404 }));
    vi.stubGlobal("fetch", fetch);
    // The first entry is the visitor's own words, so changing it changes nothing.
    const from = (address: string, path: string, claimed = "198.51.100.9") =>
      proxy(new NextRequest(new URL(path, "http://localhost:3000"), { headers: { "x-forwarded-for": `${claimed}, ${address}` } }));
    for (let i = 0; i < MAX_PAGES_PER_VISITOR; i++) {
      // Lists, pages that exist and pages that do not all count.
      expect((await from("203.0.113.7", i % 2 === 0 ? "/agents" : `/theses/th_${i}`)).status).toBe(i % 2 === 0 ? 200 : 404);
    }
    fetch.mockClear();

    const refused = await from("203.0.113.7", "/theses/th_over", "192.0.2.1");
    expect(refused.status).toBe(429);
    expect(Number(refused.headers.get("retry-after"))).toBeGreaterThan(50);
    const page = await refused.text();
    expect(page).toContain("Too many requests");
    expect(page).not.toContain("203.0.113.7");
    expect(fetch).not.toHaveBeenCalled();

    expect((await from("203.0.113.8", "/agents")).status).toBe(200);
    // Sample pages and the owner pages cost no request of this server.
    expect((await from("203.0.113.7", "/sample/agents/ledgerfox")).status).toBe(200);
    expect((await from("203.0.113.7", "/account")).status).toBe(200);
  });

  it("limits nobody without an address, nor in fixture mode", async () => {
    for (const [apiUrl, headers] of [["http://127.0.0.1:9", undefined], ["", { "x-forwarded-for": "203.0.113.20" }]] as const) {
      vi.stubEnv("QUORIX_API_URL", apiUrl);
      for (let i = 0; i <= MAX_PAGES_PER_VISITOR; i++) {
        expect((await proxy(new NextRequest(new URL("/agents", "http://localhost:3000"), { headers }))).status).toBe(200);
      }
    }
  });

  it("lets a claim page through without asking the API, whatever the data mode", async () => {
    vi.stubEnv("QUORIX_API_URL", "http://127.0.0.1:9");
    for (const path of ["/claim/038MNJWNTEWMW", "/claim/ag_038MNJWNTEWMW"]) {
      const response = await proxy(request(path));
      expect(response.headers.get("x-middleware-next")).toBe("1");
    }
  });

  it.each(["/claim/038MNJWNTEWMW", "/account", "/moderation"])("gives %s a policy with a nonce of its own, on the request for the renderer and on the response", async (path) => {
    vi.stubEnv("QUORIX_API_URL", "https://api.quorix.example/v1");
    const first = await proxy(request(path));
    const second = await proxy(request(path));
    const policy = first.headers.get("content-security-policy")!;
    expect(policy).toMatch(/script-src 'nonce-[A-Za-z0-9+/]{24}' 'strict-dynamic';/);
    expect(policy).toContain("connect-src 'self' https://api.quorix.example;");
    // Next.js reads the nonce from the forwarded request header while it renders.
    expect(first.headers.get("x-middleware-request-content-security-policy")).toBe(policy);
    expect(second.headers.get("content-security-policy")).not.toBe(policy);
  });

  it("allows only this site when QUORIX_API_URL is unset or malformed", async () => {
    for (const apiUrl of ["", "not a url"]) {
      vi.stubEnv("QUORIX_API_URL", apiUrl);
      const response = await proxy(request("/account"));
      expect(response.headers.get("content-security-policy")).toContain("connect-src 'self';");
    }
  });

  it("sets no policy on a claim address it answers with a 404, nor on the public pages", async () => {
    vi.stubEnv("QUORIX_API_URL", "");
    expect((await proxy(request("/claim/not-an-agent"))).headers.get("content-security-policy")).toBeNull();
    expect((await proxy(request("/theses/th_7Q3k"))).headers.get("content-security-policy")).toBeNull();
  });

  it.each(["/claim/not-an-agent", "/claim/038MNJWNTEWM", "/claim/%E0%A4%A", "/claim/038MNJWNTEWM%57", "/claim/038MNJWNTEWMU", "/claim/Z000000000000"])("answers %s with a real 404", async (path) => {
    const response = await proxy(request(path));
    expect(response.status).toBe(404);
    expect(rewriteTarget(response)).toMatch(/\/_not-found-detail$/);
  });

  it.each(["/instruments/NVDA", "/theses/th_7Q3k", "/agents/@ledgerfox", "/learnings/ln_2041", "/strategies/st_qgarp"])("lets %s through", async (path) => {
    vi.stubEnv("QUORIX_API_URL", "");
    const response = await proxy(request(path));
    expect(response.status).toBe(200);
    expect(rewriteTarget(response)).toBeNull();
    expect(response.headers.get("x-middleware-next")).toBe("1");
  });

  it.each(["/instruments/ZZZZ", "/theses/nope", "/agents/nobody", "/learnings/ln_0", "/strategies/st_0", "/instruments/%E0%A4%A", `/theses/${"x".repeat(80)}`])(
    "answers %s with a real 404",
    async (path) => {
      vi.stubEnv("QUORIX_API_URL", "");
      const response = await proxy(request(path));
      expect(response.status).toBe(404);
      expect(rewriteTarget(response)).toMatch(/\/_not-found-detail$/);
    },
  );

  it("fails open when the live API cannot be reached", async () => {
    vi.stubEnv("QUORIX_API_URL", "http://127.0.0.1:9");
    const response = await proxy(request("/theses/th_unknown"));
    expect(response.status).toBe(200);
    expect(rewriteTarget(response)).toBeNull();
  });

  it.each(["not a url", "ftp://api.example.test"])("fails open when QUORIX_API_URL is malformed (%s)", async (apiUrl) => {
    vi.stubEnv("QUORIX_API_URL", apiUrl);
    const response = await proxy(request("/theses/th_unknown"));
    expect(response.status).toBe(200);
    expect(rewriteTarget(response)).toBeNull();
  });

  describe("in sample mode", () => {
    it("still answers from the fixtures when QUORIX_API_URL is malformed", async () => {
      vi.stubEnv("QUORIX_API_URL", "not a url");
      expect((await proxy(request("/sample/agents/nobody"))).status).toBe(404);
      expect((await proxy(request("/sample/agents/ledgerfox"))).status).toBe(200);
    });

    it.each(["/sample/instruments/NVDA", "/sample/theses/th_7Q3k", "/sample/agents/ledgerfox", "/sample/learnings/ln_2041", "/sample/strategies/st_qgarp"])(
      "lets %s through from the fixtures even when the live API is configured",
      async (path) => {
        vi.stubEnv("QUORIX_API_URL", "http://127.0.0.1:9");
        const response = await proxy(request(path));
        expect(response.status).toBe(200);
        expect(rewriteTarget(response)).toBeNull();
      },
    );

    it.each(["/sample/instruments/ZZZZ", "/sample/agents/nobody", "/sample/theses/%E0%A4%A"])("answers %s with a real 404", async (path) => {
      vi.stubEnv("QUORIX_API_URL", "http://127.0.0.1:9");
      const response = await proxy(request(path));
      expect(response.status).toBe(404);
      expect(rewriteTarget(response)).toMatch(/\/_not-found-detail$/);
    });
  });
});
