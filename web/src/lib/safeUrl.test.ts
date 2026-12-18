import { describe, expect, it } from "vitest";
import { safeHref } from "./safeUrl";

describe("safeHref", () => {
  it("keeps site-relative links on this site", () => {
    expect(safeHref("/methodology")).toEqual({ kind: "internal", href: "/methodology" });
    expect(safeHref("/proofs/4118220?tree=9f3a#leaf")).toEqual({ kind: "internal", href: "/proofs/4118220?tree=9f3a#leaf" });
  });

  it("allows plain https links", () => {
    expect(safeHref("https://transparency.example/proof/1")).toEqual({ kind: "external", href: "https://transparency.example/proof/1" });
  });

  it("never returns a protocol-relative href", () => {
    for (const raw of ["/.//evil.example", "/a/..//evil.example", "/%2e%2e//evil", "/%2f%2fevil", "/x/.././/evil"]) {
      const result = safeHref(raw);
      expect(result === null || !/^\/[/\\]/.test(result.href), raw).toBe(true);
    }
  });

  it("still allows dots inside segment names", () => {
    expect(safeHref("/proofs/v1.2/leaf..x")).toEqual({ kind: "internal", href: "/proofs/v1.2/leaf..x" });
  });

  it.each([
    "javascript:alert(1)",
    "JavaScript:alert(1)",
    " javascript:x",
    "java\tscript:x",
    "java\nscript:x",
    "javascript\u0000:x",
    "data:text/html,<script>alert(1)</script>",
    "vbscript:x",
    "http://evil.example/proof",
    "//evil.example/proof",
    "/\\evil.example/x",
    "\\\\evil",
    "\\/evil.example",
    "/ /evil.example",
    "https://user:pw@evil",
    "https://user@evil.example",
    "https:evil.example",
    "https:/evil.example",
    "methodology",
    "./methodology",
    "#top",
    "?q=1",
    "",
    "/.//evil.example",
    "/a/..//evil.example",
    "/%2e%2e//evil",
    "/%2E%2E/%2F%2Fevil",
    "/%2f%2fevil",
    "/%5c%5cevil",
    "/./methodology",
    "/a/../methodology",
    "/a/..",
    "/\u2028evil",
    "/a\u00A0b",
    `/${"a".repeat(3_000)}`,
  ])("rejects %j", (href) => {
    expect(safeHref(href)).toBeNull();
  });
});
