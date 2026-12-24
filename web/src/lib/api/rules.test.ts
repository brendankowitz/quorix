import { describe, expect, it, vi } from "vitest";
import { API_TIMEOUT_MS } from "./liveClient";
import { fetchRules, rulesUrl } from "./rules";

const answer = (body: unknown, status = 200) => vi.fn<typeof fetch>(async () => new Response(JSON.stringify(body), { status }));

describe("fetchRules", () => {
  it("reads the rules from the fixed path on the configured API", async () => {
    const doFetch = answer({ version: "2026-01", sha256: "ab12", text: "# Rules\n\n1. Be testable." });
    const rules = await fetchRules("https://api.quorix.example", doFetch);
    expect(rules).toEqual({ version: "2026-01", sha256: "ab12", text: "# Rules\n\n1. Be testable." });
    expect(doFetch.mock.calls[0]![0]).toBe("https://api.quorix.example/v1/rules/current");
    expect(rulesUrl("https://api.quorix.example")).toBe("https://api.quorix.example/v1/rules/current");
  });

  it.each([
    ["an error status", answer({ detail: "no" }, 503)],
    ["a body without the text", answer({ version: "2026-01", sha256: "ab12" })],
    ["an empty text", answer({ version: "2026-01", sha256: "ab12", text: " " })],
    ["a body that is not an object", answer("rules")],
    ["an unreachable API", vi.fn<typeof fetch>(async () => Promise.reject(new TypeError("fetch failed")))],
    ["a timeout", vi.fn<typeof fetch>(async () => Promise.reject(new DOMException("timed out", "TimeoutError")))],
  ])("returns null for %s", async (_, doFetch) => {
    expect(await fetchRules("https://api.quorix.example", doFetch)).toBeNull();
  });

  it("waits as long as the other pages do for the API to start", async () => {
    const timeout = vi.spyOn(AbortSignal, "timeout");
    try {
      const doFetch = answer({});
      await fetchRules("https://api.quorix.example", doFetch);
      expect(timeout).toHaveBeenCalledWith(API_TIMEOUT_MS);
      expect(doFetch.mock.calls[0]![1]?.signal).toBe(timeout.mock.results[0]?.value);
    } finally {
      timeout.mockRestore();
    }
  });
});
