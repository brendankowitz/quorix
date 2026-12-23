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

  it("lets a long handle, or the name of an instrument, have more words than items are searched for", () => {
    for (const q of ["a_b_c_d_e_f_g", "@A_B_C_D_E_F_G"]) {
      expect(problemOf({ q })).toBe("search");
      expect(problemOf({ q, type: "agent" })).toBe("search");
      expect(problemOf({ q, type: "thesis" })).toBe("too_many_words");
      expect(problemOf({ q, market: "us" })).toBe("too_many_words");
      expect(problemOf({ q, agent: "ledgerfox" })).toBe("too_many_words");
      expect(problemOf({ q, context: "sector:utilities" })).toBe("too_many_words");
    }
    const name = "one two three four five six seven";
    expect(problemOf({ q: name, type: "instrument" })).toBe("search");
    expect(problemOf({ q: name, type: "instrument", market: "us" })).toBe("search");
    expect(problemOf({ q: name, type: "instrument", agent: "ledgerfox" })).toBe("too_many_words");
    expect(problemOf({ q: name, type: "agent" })).toBe("too_many_words");
  });

  it("counts words as the API folds them, and leaves the count to the API when only the API can tell", () => {
    expect(problemOf({ q: "café cafe CAFE\u0301 two three four five six" })).toBe("search");
    expect(problemOf({ q: "café two three four five six seven" })).toBe("too_many_words");
    // Cyrillic letters that look Latin: the API reads the first two words as one.
    expect(problemOf({ q: "copper \u0441\u043e\u0440\u0440er two three four five six" })).toBe("search");
    expect(problemOf({ q: `${"x".repeat(64)}a ${"x".repeat(64)}b two three four five six` })).toBe("search");
  });

  it("refuses hidden and control characters as the API does", () => {
    for (const hidden of ["\u202E", "\u2066", "\u200F", "\u{E0041}", "\u3164", "\u2028", "\uE000", "\u0007", "\r", "\u0301\u0301\u0301\u0301"]) {
      expect(problemOf({ q: `grow${hidden}th` })).toBe("refused");
    }
    // The API drops these, or takes them as a space.
    for (const harmless of ["\u200B", "\u00AD", "\uFE0F", "\u00A0", "\t", "\r\n", "\u0301\u0301\u0301"]) {
      expect(problemOf({ q: `grow${harmless}th` })).toBe("search");
    }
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
