import { describe, expect, it } from "vitest";
import { isLearningsCursor } from "./learningsCursor";

describe("isLearningsCursor", () => {
  it("accepts a sealed cursor and the sample cursor", () => {
    expect(isLearningsCursor("sample-2")).toBe(true);
    expect(isLearningsCursor("AZaz09_-")).toBe(true);
  });

  it("refuses a cursor the API could not have sealed", () => {
    expect(isLearningsCursor("")).toBe(false);
    expect(isLearningsCursor("nope!")).toBe(false);
    expect(isLearningsCursor("a".repeat(1025))).toBe(false);
  });
});
