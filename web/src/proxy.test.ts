import { NextRequest } from "next/server";
import { afterEach, describe, expect, it, vi } from "vitest";
import { config, proxy } from "./proxy";

const request = (path: string) => new NextRequest(new URL(path, "http://localhost:3000"));
const rewriteTarget = (response: Response) => response.headers.get("x-middleware-rewrite");

describe("proxy", () => {
  afterEach(() => {
    vi.unstubAllEnvs();
  });

  it("only runs on the detail pages, their sample copies and the claim page", () => {
    const live = ["/instruments/:symbol", "/theses/:id", "/agents/:handle", "/learnings/:id", "/strategies/:id"];
    expect(config.matcher).toEqual([...live, ...live.map((m) => `/sample${m}`), "/claim/:id", "/account", "/moderation"]);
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
