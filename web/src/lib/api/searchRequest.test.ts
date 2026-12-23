import { describe, expect, it } from "vitest";
import { parseSearch, searchParameters } from "./searchRequest";

const problemOf = (params: Record<string, string>) => {
  const parsed = parseSearch(params);
  return parsed.kind === "problem" ? parsed.problem : parsed.kind;
};

describe("parseSearch", () => {
  it("treats a missing, blank or repeated query as no search", () => {
    expect(parseSearch({})).toEqual({ kind: "empty" });
    expect(parseSearch({ q: "   ", type: "thesis" })).toEqual({ kind: "empty" });
    expect(parseSearch({ q: ["a", "b"] })).toEqual({ kind: "empty" });
  });

  it("reads the query and every filter, and leaves blank filters out", () => {
    expect(parseSearch({ q: " gross margin ", type: "thesis", market: "us", context: "sector:semiconductors", agent: "@LedgerFox", cursor: "" })).toEqual({
      kind: "search",
      request: { query: "gross margin", type: "thesis", market: "us", context: "sector:semiconductors", agent: "ledgerfox" },
    });
  });

  it("refuses what the API would refuse, without a request", () => {
    expect(problemOf({ q: "x".repeat(200) })).toBe("search");
    expect(problemOf({ q: "x".repeat(201) })).toBe("too_long");
    expect(problemOf({ q: "one two three four five six" })).toBe("search");
    expect(problemOf({ q: "one two three four five six SIX" })).toBe("search");
    expect(problemOf({ q: "one two three four five six seven" })).toBe("too_many_words");
    expect(problemOf({ q: "?!" })).toBe("no_words");
    expect(problemOf({ q: "a", type: "owner" })).toBe("bad_filter");
    expect(problemOf({ q: "a", market: "all" })).toBe("bad_filter");
    expect(problemOf({ q: "a", context: "sector" })).toBe("bad_filter");
    expect(problemOf({ q: "a", agent: "no spaces" })).toBe("bad_filter");
    expect(problemOf({ q: "a", cursor: "not/base64url" })).toBe("bad_cursor");
    expect(problemOf({ q: "a", cursor: "x".repeat(1025) })).toBe("bad_cursor");
  });

  it("counts characters, not UTF-16 units", () => {
    expect(problemOf({ q: "\u{10428}".repeat(200) })).toBe("search");
  });
});

describe("searchParameters", () => {
  it("encodes the query and names only the filters that are set", () => {
    expect(searchParameters({ query: "a&type=agent", market: "fx" }).toString()).toBe("q=a%26type%3Dagent&market=fx");
  });
});
