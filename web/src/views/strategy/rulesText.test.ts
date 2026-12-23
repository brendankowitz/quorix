import { describe, expect, it } from "vitest";
import { indentRules } from "./rulesText";

describe("indentRules", () => {
  it("indents nested objects and lists", () => {
    expect(indentRules('{"gates":[{"op":"le"}],"exits":[],"x":{}}')).toBe('{\n  "gates": [\n    {\n      "op": "le"\n    }\n  ],\n  "exits": [],\n  "x": {}\n}');
  });

  it("changes nothing but whitespace between tokens", () => {
    const rules = '{ "a": 12345678901234567890.10, "a": 1e400, "s": "x , { \\" } : y",\n "t": [true, null] }';
    const outsideStrings = (text: string) => (text.match(/"(?:[^"\\]|\\.)*"|[^\s"]/g) ?? []).join("");
    expect(outsideStrings(indentRules(rules))).toBe(outsideStrings(rules));
    expect(indentRules(rules)).toContain("12345678901234567890.10");
    expect(indentRules(rules)).toContain('"x , { \\" } : y"');
  });

  it("returns text that is not JSON as it is", () => {
    expect(indentRules("")).toBe("");
    expect(indentRules("<b>{not json")).toBe("<b>{not json");
  });
});
