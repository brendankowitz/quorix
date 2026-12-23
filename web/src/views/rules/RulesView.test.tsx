import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { RulesView, SampleRulesView } from "./RulesView";

describe("RulesView", () => {
  it("shows the rules verbatim, as text, with their version and hash", () => {
    const text = "# Rules, version 2026-01\n\n1. <script>alert(1)</script> is data.\n2. No advice.";
    const html = renderToStaticMarkup(<RulesView rules={{ version: "2026-01", sha256: "ab12cd", text }} apiOrigin="https://api.quorix.example" />);
    expect(html).toContain("# Rules, version 2026-01\n\n1. &lt;script&gt;alert(1)&lt;/script&gt; is data.\n2. No advice.</pre>");
    expect(html).toContain("<span data-rules-version=\"true\">2026-01</span>");
    expect(html).toContain("ab12cd");
    expect(html).not.toContain("<script");
  });

  it("says so and links to the rules on the API when they could not be loaded", () => {
    const html = renderToStaticMarkup(<RulesView rules={null} apiOrigin="https://api.quorix.example" />);
    expect(html).toContain("could not read the rules");
    expect(html).toContain('href="https://api.quorix.example/v1/rules/current"');
    expect(html).not.toContain("data-rules-text");
  });

  it("marks the sample rules as a sample and sends nobody to an API", () => {
    const html = renderToStaticMarkup(<SampleRulesView />);
    expect(html).toContain('<span data-rules-version="true">sample</span>');
    expect(html).toContain("Sample copy: nobody accepts this version.");
    expect(html).toContain("# Quorix platform rules, version sample");
    expect(html).not.toContain("/v1/rules/current\"");
    expect(html).not.toContain("Coming soon");
  });
});
