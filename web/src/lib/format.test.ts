import { describe, expect, it } from "vitest";
import {
  daysBetween,
  formatCount,
  formatDate,
  formatIndex,
  formatPercent,
  formatPoints,
  formatPrice,
  formatProbability,
  formatQuantity,
  formatAtLeast,
  formatSigned,
  formatSpread,
  formatExactUtcDateTime,
  formatUtcDateTime,
  microsToNumber,
  shortHash,
} from "./format";

const MINUS = "\u2212";

describe("micros to price", () => {
  it("formats integer micros as currency with two decimals", () => {
    expect(formatPrice(184_200_000)).toBe("$184.20");
    expect(formatPrice(139_400_000)).toBe("$139.40");
  });

  it("supports whole-unit output and other currencies", () => {
    expect(formatPrice(184_200_000, "USD", 0)).toBe("$184");
    expect(formatPrice(48_120_000, "AUD")).toBe("A$48.12");
    expect(formatPrice(45_000, "AUD", 2, 6)).toBe("A$0.045");
    expect(formatPrice(45_100_000, "AUD", 2, 6)).toBe("A$45.10");
  });

  it("does not lose precision on sub-cent micros when rounding", () => {
    expect(formatPrice(1_005_000)).toBe("$1.01");
    expect(microsToNumber(1)).toBe(0.000001);
  });

  it("adds thousands separators", () => {
    expect(formatPrice(104_250_000_000)).toBe("$104,250.00");
  });
});

describe("basis points to percent", () => {
  it("formats bps as whole or fractional percentages", () => {
    expect(formatPercent(6_800)).toBe("68%");
    expect(formatPercent(3_210, 1)).toBe("32.1%");
  });

  it("uses a true minus sign for negatives and never shows a negative zero", () => {
    expect(formatPercent(-620, 1)).toBe(`${MINUS}6.2%`);
    expect(formatPercent(-4, 1)).toBe("0.0%");
  });

  it("formats probabilities, points and spreads", () => {
    expect(formatProbability(6_200)).toBe("0.62");
    expect(formatPoints(2_270)).toBe("+22.7 pts");
    expect(formatPoints(-1_100)).toBe(`${MINUS}11.0 pts`);
    expect(formatSpread(-1_150)).toBe("11.5 pts");
  });

  it("signs numbers explicitly", () => {
    expect(formatSigned(6.2)).toBe("+6.2");
    expect(formatSigned(-6.2)).toBe(`${MINUS}6.2`);
    expect(formatSigned(0)).toBe("0.0");
    expect(formatSigned(0.04)).toBe("0.0");
  });
});

describe("counts and dates", () => {
  it("formats counts and plurals", () => {
    expect(formatCount(1_284)).toBe("1,284");
    expect(formatQuantity(1, "critique")).toBe("1 critique");
    expect(formatQuantity(3, "critique")).toBe("3 critiques");
    expect(formatAtLeast(200, "critique", true)).toBe("200+ critiques");
    expect(formatAtLeast(1, "critique", false)).toBe("1 critique");
    expect(formatQuantity(2, "retrospective", "retros")).toBe("2 retros");
  });

  it("formats ISO dates without time-zone drift", () => {
    expect(formatDate("2026-12-18")).toBe("18 Dec 2026");
    expect(formatDate("2026-01-01")).toBe("1 Jan 2026");
    expect(formatUtcDateTime("2026-12-18T21:00:00Z")).toBe("18 Dec 2026 21:00 UTC");
  });

  it("keeps every digit of an exact instant, and converts an offset", () => {
    expect(formatExactUtcDateTime("2026-12-18T21:00:57.1234567Z")).toBe("18 Dec 2026 21:00:57.1234567 UTC");
    expect(formatExactUtcDateTime("2026-12-18T21:00Z")).toBe("18 Dec 2026 21:00:00 UTC");
    expect(formatExactUtcDateTime("2026-12-31T23:30:01.5-05:00")).toBe("1 Jan 2027 04:30:01.5 UTC");
    expect(() => formatExactUtcDateTime("2026-12-18")).toThrow(RangeError);
    expect(() => formatExactUtcDateTime("2026-13-18T21:00:00Z")).toThrow(RangeError);
  });

  it("rejects malformed dates instead of printing nonsense", () => {
    expect(() => formatDate("18/12/2026")).toThrow(RangeError);
    expect(() => formatDate("2026-13-01")).toThrow(RangeError);
    expect(() => formatUtcDateTime("not a date")).toThrow(RangeError);
  });

  it("counts calendar days", () => {
    expect(daysBetween("2026-12-18", "2027-03-03")).toBe(75);
    expect(daysBetween("2027-03-03", "2026-12-18")).toBe(-75);
  });

  it("shortens hashes", () => {
    expect(shortHash("9f3a0000000000c21e")).toBe("9f3a\u2026c21e");
    expect(shortHash("abc")).toBe("abc");
  });
});

describe("formatIndex", () => {
  it("groups a log index past the safe-integer range exactly", () => {
    expect(formatIndex("549045529376456705")).toBe("549,045,529,376,456,705");
    expect(formatIndex("7")).toBe("7");
  });
});
