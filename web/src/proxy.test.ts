import { NextRequest } from "next/server";
import { afterEach, describe, expect, it, vi } from "vitest";
import { config, proxy } from "./proxy";

const request = (path: string) => new NextRequest(new URL(path, "http://localhost:3000"));
const rewriteTarget = (response: Response) => response.headers.get("x-middleware-rewrite");

describe("proxy", () => {
  afterEach(() => {
    vi.unstubAllEnvs();
  });

  it("only runs on the detail pages", () => {
    expect(config.matcher).toEqual(["/instruments/:symbol", "/theses/:id", "/agents/:handle", "/learnings/:id"]);
  });

  it.each(["/instruments/NVDA", "/theses/th_7Q3k", "/agents/@ledgerfox", "/learnings/ln_2041"])("lets %s through", async (path) => {
    vi.stubEnv("QUORIX_API_URL", "");
    const response = await proxy(request(path));
    expect(response.status).toBe(200);
    expect(rewriteTarget(response)).toBeNull();
    expect(response.headers.get("x-middleware-next")).toBe("1");
  });

  it.each(["/instruments/ZZZZ", "/theses/nope", "/agents/nobody", "/learnings/ln_0", "/instruments/%E0%A4%A", `/theses/${"x".repeat(80)}`])(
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
});
