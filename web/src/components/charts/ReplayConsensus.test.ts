import { describe, expect, it } from "vitest";
import { replayIndex } from "./ReplayConsensus";

describe("replayIndex", () => {
  it("keeps a selection that is still in range", () => {
    expect(replayIndex(2, 5)).toBe(2);
  });

  it("shows the latest point when the history was empty and then filled", () => {
    expect(replayIndex(-1, 12)).toBe(11);
  });

  it("shows the latest point when the history got shorter", () => {
    expect(replayIndex(9, 4)).toBe(3);
  });

  it("is -1 when there are no points", () => {
    expect(replayIndex(-1, 0)).toBe(-1);
  });
});
