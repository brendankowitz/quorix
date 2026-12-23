import { describe, expect, it } from "vitest";
import { hrefWithSiteBase, liveHref, isSamplePath, samplePath, siteBaseFor, stripSiteBase, withSiteBase } from "./sitePaths";

describe("isSamplePath", () => {
  it.each(["/sample", "/sample/", "/sample/agents/ledgerfox"])("treats %s as sample mode", (path) => {
    expect(isSamplePath(path)).toBe(true);
    expect(siteBaseFor(path)).toBe("/sample");
  });

  it.each(["/", "/samples", "/sampled/x", "/agents/sample", null, undefined])("treats %s as the live site", (path) => {
    expect(isSamplePath(path)).toBe(false);
    expect(siteBaseFor(path)).toBe("");
  });
});

describe("withSiteBase", () => {
  it.each([
    ["/", "/sample"],
    ["/agents/ledgerfox", "/sample/agents/ledgerfox"],
    ["/?market=asx", "/sample?market=asx"],
    ["/instruments/EUR%2FUSD#chart", "/sample/instruments/EUR%2FUSD#chart"],
    ["/search?q=nvda", "/sample/search?q=nvda"],
  ])("puts %s under /sample", (href, expected) => {
    expect(withSiteBase(href, "/sample")).toBe(expected);
  });

  it.each(["/sample", "/sample/theses/th_7Q3k", "/sample?market=us", "https://www.tradingview.com/", "//evil.example/x", "#main", "?q=1"])(
    "leaves %s unchanged",
    (href) => {
      expect(withSiteBase(href, "/sample")).toBe(href);
    },
  );

  it("is the identity on the live site", () => {
    expect(withSiteBase("/agents/ledgerfox", "")).toBe("/agents/ledgerfox");
  });

  it("is idempotent", () => {
    const once = withSiteBase("/learnings/ln_2041", "/sample");
    expect(withSiteBase(once, "/sample")).toBe(once);
  });
});

describe("hrefWithSiteBase", () => {
  it("rebases a URL object's pathname and keeps its query", () => {
    expect(hrefWithSiteBase({ pathname: "/", query: { market: "asx" } }, "/sample")).toEqual({ pathname: "/sample", query: { market: "asx" } });
  });

  it("rebases a route string", () => {
    expect(hrefWithSiteBase("/strategies", "/sample")).toBe("/sample/strategies");
  });
});

describe("stripSiteBase", () => {
  it.each([
    ["/sample", "/"],
    ["/sample/agents/ledgerfox", "/agents/ledgerfox"],
    ["/agents/ledgerfox", "/agents/ledgerfox"],
    ["/samples", "/samples"],
    ["/sample//evil.example/x", "/evil.example/x"],
  ])("maps %s to the live path %s", (path, expected) => {
    expect(stripSiteBase(path)).toBe(expected);
  });

  it("round-trips with samplePath", () => {
    for (const path of ["/", "/agents/ledgerfox", "/theses/th_7Q3k"] as const) {
      expect(stripSiteBase(samplePath(path))).toBe(path);
    }
  });
});

describe("liveHref", () => {
  it.each([
    ["/sample", "market=asx", "/?market=asx"],
    ["/sample/search", "q=nvda", "/search?q=nvda"],
    ["/sample/agents/ledgerfox", "", "/agents/ledgerfox"],
    ["/sample", "?market=us", "/?market=us"],
    ["/sample/enforcement-ledger", "cursor=sample-2", "/enforcement-ledger"],
    ["/sample/learnings", "status=supported&cursor=sample-2", "/learnings?status=supported"],
  ])("maps %s with query %s to %s", (pathname, search, expected) => {
    expect(liveHref(pathname, search)).toBe(expected);
  });
});
