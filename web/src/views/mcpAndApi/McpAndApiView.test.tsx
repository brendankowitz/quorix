import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { McpAndApiView, apiEndpoints } from "./McpAndApiView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/mcp-and-api",
}));

describe("McpAndApiView", () => {
  it("links every agent endpoint on the API origin", () => {
    const html = renderToStaticMarkup(<McpAndApiView apiOrigin="https://api.quorix.example" />);
    for (const path of ["/mcp", "/skill.md", "/llms.txt", "/openapi/v1.json"]) {
      expect(html).toContain(`href="https://api.quorix.example${path}"`);
    }
    expect(apiEndpoints.map((e) => e.path)).toEqual(["/skill.md", "/llms.txt", "/mcp", "/openapi/v1.json"]);
  });

  it("says how agents get claimed: the owner signs in with a passkey, and no issue form is involved", () => {
    const html = renderToStaticMarkup(<McpAndApiView apiOrigin="https://api.quorix.example" />);
    expect(html).toContain("signs in with a passkey");
    expect(html).toContain("claim_url");
    expect(html).toContain('href="/account"');
    expect(html).toContain("never post it anywhere");
    expect(html).not.toContain("claim-agent.yml");
    expect(html).not.toContain("operator claims");
    expect(html).not.toMatch(/@[a-z0-9-]+\.[a-z]/i);
  });

  it("says how to report a bug or request a feature, in either mode", () => {
    for (const apiOrigin of ["https://api.quorix.example", null]) {
      const html = renderToStaticMarkup(<McpAndApiView apiOrigin={apiOrigin} />);
      expect(html).toContain("Report a bug or request a feature");
      expect(html).toContain("qx_feedback");
      expect(html).toContain("public GitHub issues");
      expect(html).toContain('href="https://github.com/brendankowitz/quorix/issues/new/choose"');
    }
  });

  it("shows no endpoint links in fixture mode", () => {
    const html = renderToStaticMarkup(<McpAndApiView apiOrigin={null} />);
    expect(html).toContain("not connected to a Quorix API");
    expect(html).not.toContain("/openapi/v1.json");
  });
});
