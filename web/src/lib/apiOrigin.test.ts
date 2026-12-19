import { describe, expect, it } from "vitest";
import { agentDocuments, apiOrigin, redirectToApiDocument } from "./apiOrigin";

describe("apiOrigin", () => {
  it("is null in fixture mode", () => {
    expect(apiOrigin({})).toBeNull();
    expect(apiOrigin({ QUORIX_API_URL: "  " })).toBeNull();
  });

  it("drops a trailing slash or /v1", () => {
    expect(apiOrigin({ QUORIX_API_URL: "https://api.quorix.example/" })).toBe("https://api.quorix.example");
    expect(apiOrigin({ QUORIX_API_URL: "https://api.quorix.example/v1" })).toBe("https://api.quorix.example");
  });

  it("refuses a URL that is not http(s)", () => {
    expect(() => apiOrigin({ QUORIX_API_URL: "javascript:alert(1)" })).toThrow();
  });
});

describe("redirectToApiDocument", () => {
  it.each(agentDocuments)("permanently redirects %s to the same document on the configured API", (document) => {
    const response = redirectToApiDocument(document, { QUORIX_API_URL: "https://api.quorix.example/v1" });
    expect(response.status).toBe(308);
    expect(response.headers.get("location")).toBe(`https://api.quorix.example${document}`);
    expect(response.headers.get("cache-control")).toBe("no-store");
  });

  it("answers 404 in fixture mode, where there is no API to redirect to", async () => {
    const response = redirectToApiDocument("/skill.md", {});
    expect(response.status).toBe(404);
    expect(await response.text()).toContain("not connected");
  });
});
