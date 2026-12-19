import { describe, expect, it } from "vitest";
import { consensusBucket, targetScale, tileLabel } from "./consensus";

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
    expect(tileLabel({ bullBps: 6_800, counted: 212 })).toBe("\u25B2 68% bull \u00B7 n 212");
    expect(tileLabel({ bullBps: 3_400, counted: 96 })).toBe("\u25BC 34% bull \u00B7 n 96");
  });

  it("never calls mixed consensus bullish", () => {
    expect(tileLabel({ bullBps: 5_100, counted: 64 })).toBe("\u25C6 51% \u00B7 n 64");
  });

  it("shortens for narrow tiles", () => {
    expect(tileLabel({ bullBps: 6_800, counted: 212 }, "short")).toBe("\u25B2 68% \u00B7 n 212");
    expect(tileLabel({ bullBps: 6_800, counted: 212 }, "minimal")).toBe("\u25B2 68%");
  });

  it("shows no direction when nothing is counted", () => {
    for (const length of ["full", "short", "minimal"] as const) {
      const label = tileLabel({ bullBps: null, counted: 0 }, length);
      expect(label).not.toMatch(/[\u25B2\u25BC\u25C6%]/);
    }
    expect(tileLabel({ bullBps: null, counted: 0 })).toBe("\u2013 no counted theses");
  });
});

describe("targetScale", () => {
  it("keeps a flat consensus finite and centred", () => {
    const x = targetScale(50_000_000, 50_000_000, 50_000_000, 10, 290);
    expect(Number.isFinite(x(50_000_000))).toBe(true);
    expect(x(50_000_000)).toBeCloseTo(150);
  });

  it("keeps a flat consensus at zero finite", () => {
    expect(Number.isFinite(targetScale(0, 0, 0, 10, 290)(0))).toBe(true);
  });

  it("places the band inside the range with padding", () => {
    const x = targetScale(100_000_000, 90_000_000, 130_000_000, 10, 290);
    expect(x(90_000_000)).toBeGreaterThan(10);
    expect(x(130_000_000)).toBeLessThan(290);
    expect(x(90_000_000)).toBeLessThan(x(100_000_000));
  });
});

