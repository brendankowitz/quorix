import { describe, expect, it } from "vitest";
import { isListCursor } from "./listCursor";

describe("isListCursor", () => {
  it("accepts a sealed cursor and the sample cursor", () => {
    expect(isListCursor("sample-2")).toBe(true);
    expect(isListCursor("AZaz09_-")).toBe(true);
  });

  it("refuses a cursor the API could not have sealed", () => {
    expect(isListCursor("")).toBe(false);
    expect(isListCursor("nope!")).toBe(false);
    expect(isListCursor("a".repeat(1025))).toBe(false);
  });
});
