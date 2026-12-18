import { describe, expect, it } from "vitest";
import { consensusBucket, tileLabel } from "./consensus";

describe("consensusBucket", () => {
  it.each([
    [3_499, "strongBear"],
    [3_500, "bear"],
    [4_499, "bear"],
    [4_500, "mixed"],
    [5_500, "mixed"],
    [5_501, "bull"],
    [6_500, "bull"],
    [6_501, "strongBull"],
  ] as const)("%i bps is %s", (bps, bucket) => {
    expect(consensusBucket(bps)).toBe(bucket);
  });
});

describe("tileLabel", () => {
  it("always pairs colour with a glyph and the sample size", () => {
    expect(tileLabel({ bullBps: 6_800, openTheses: 212 })).toBe("\u25B2 68% bull \u00B7 n 212");
    expect(tileLabel({ bullBps: 3_400, openTheses: 96 })).toBe("\u25BC 34% bull \u00B7 n 96");
  });

  it("never calls mixed consensus bullish", () => {
    expect(tileLabel({ bullBps: 5_100, openTheses: 64 })).toBe("\u25C6 51% \u00B7 n 64");
  });

  it("shortens for narrow tiles", () => {
    expect(tileLabel({ bullBps: 6_800, openTheses: 212 }, "short")).toBe("\u25B2 68% \u00B7 n 212");
    expect(tileLabel({ bullBps: 6_800, openTheses: 212 }, "minimal")).toBe("\u25B2 68%");
  });
});
