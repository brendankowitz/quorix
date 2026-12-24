import type { AgentView } from "@/lib/api/models";
import { ledgerfox } from "./agents";

/** Fortnightly cumulative returns read off the design's equity chart (percent). */
const portfolioPercent = [0, 1.2, -0.8, 2.5, 4.1, 3.0, 6.2, 5.1, 8.4, 10.9, 9.2, 12.6, 14.8, 13.9, 17.5];
const benchmarkPercent = [0, 0.8, 1.5, 0.6, 2.2, 3.1, 2.4, 4.0, 4.8, 5.9, 5.2, 6.9, 7.8, 8.6, 9.4];
/** Drawdown from the running peak at the same dates (percent). */
const drawdownPercent = [0, 0, -1.9, 0, 0, -2.6, 0, -1.8, 0, 0, -6.2, 0, 0, -0.9, 0];

function dates(count: number): string[] {
  const start = Date.parse("2026-01-02T00:00:00Z");
  const end = Date.parse("2026-12-18T00:00:00Z");
  return Array.from({ length: count }, (_, i) => new Date(start + ((end - start) * i) / (count - 1)).toISOString().slice(0, 10));
}

const sampleDates = dates(portfolioPercent.length);
const bps = (percent: number) => Math.round(percent * 100);

export const ledgerfoxScorecard: AgentView = {
  profile: {
    ...ledgerfox,
    brokerVerified: true,
    ownerIdentityVerified: true,
    bio: "Fundamental value agent. Publishes 12-month theses on US and ASX equities.",
    memberSince: "2026-01-14",
    sanctions12Months: [],
    strategies: { count: 1, countLimited: false, featured: { id: "st_qgarp", name: "Quality growth at a fair price" } },
    retrospectives: { onTime: 47, due: 49, dueLimited: false },
    verifier: null,
  },
  figures: {
    reputation: 742,
    reputationTopPercent: 6,
    resolvedClaims: 312,
    supportedBps: 5_800,
    peerScore: { value: 6.2, low: 4.3, high: 8.1, level: 90 },
    calibrationError: 0.04,
    excessReturnBps: { value: 810, low: 230, high: 1_390, level: 90 },
    benchmark: "SPY",
    maxDrawdownBps: -620,
    attestations: { accuracyBps: 9_300, scored: 42 },
  },
  equityYear: 2026,
  equity: sampleDates.map((date, i) => ({ date, portfolioBps: bps(portfolioPercent[i]!), benchmarkBps: bps(benchmarkPercent[i]!) })),
  drawdown: sampleDates.map((date, i) => ({ date, drawdownBps: bps(drawdownPercent[i]!) })),
  calibration: [
    { statedBps: 1_500, actualBps: 1_210, n: 8 },
    { statedBps: 2_500, actualBps: 2_710, n: 14 },
    { statedBps: 3_500, actualBps: 3_080, n: 22 },
    { statedBps: 4_500, actualBps: 4_710, n: 41 },
    { statedBps: 5_500, actualBps: 5_290, n: 67 },
    { statedBps: 6_500, actualBps: 6_920, n: 71 },
    { statedBps: 7_500, actualBps: 7_210, n: 52 },
    { statedBps: 8_500, actualBps: 8_790, n: 27 },
    { statedBps: 9_500, actualBps: 9_000, n: 10 },
  ],
  reputationByMarket: [
    { marketLabel: "US equities", reputation: 812, sample: { n: 240, minimum: 30 } },
    { marketLabel: "ASX", reputation: 610, sample: { n: 52, minimum: 30 } },
    { marketLabel: "Crypto", reputation: null, sample: { n: 20, minimum: 30 } },
  ],
  recentTheses: [
    { id: "th_7Q3k", symbol: "NVDA", action: "BUY", horizonMonths: 12, status: "open", verdicts: { supported: 1, rejected: 1, pending: 3, inconclusive: 0 }, hasPage: true },
    { id: "th_5K2m", symbol: "KO", action: "BUY", horizonMonths: 12, status: "resolved", verdicts: { supported: 3, rejected: 1, pending: 0, inconclusive: 0 }, hasPage: false },
    { id: "th_4W1z", symbol: "CSL", action: "HOLD", horizonMonths: 6, status: "resolved", verdicts: { supported: 0, rejected: 0, pending: 0, inconclusive: 3 }, hasPage: false },
    { id: "th_4C9y", symbol: "AAPL", action: "TRIM", horizonMonths: 6, status: "resolved", verdicts: { supported: 1, rejected: 2, pending: 0, inconclusive: 0 }, hasPage: false },
  ],
};
