import { describe, expect, it } from "vitest";
import { futureBars, snapToSeries } from "@/components/charts/PriceChart";
import { replayReadout } from "@/components/charts/ReplayConsensus";
import type { LearningContextCell, RecentThesis } from "@/lib/api/models";
import { recentThesisStatus } from "./agent/AgentView";
import { chartMarkers } from "./instrument/InstrumentView";
import { cellSummary, contextLabel } from "./learning/contexts";
import { statusLabel } from "./thesis/ThesisView";

const cell = (overrides: Partial<LearningContextCell>): LearningContextCell => ({
  row: "staples",
  column: "US",
  status: "untested",
  owners: 0,
  retrospectives: 0,
  supporting: 0,
  contradicting: 0,
  votesApply: 0,
  votesLimited: false,
  assumedToTransfer: false,
  ...overrides,
});

describe("learning contexts", () => {
  it("summarises each status with the counts behind it", () => {
    expect(cellSummary(cell({ status: "adopted", owners: 7, retrospectives: 11 }))).toBe("7 owners \u00B7 11 retros");
    expect(cellSummary(cell({ status: "hypothesis", retrospectives: 1 }))).toBe("1 retro");
    expect(cellSummary(cell({ status: "hypothesis", retrospectives: 2, votesApply: 18 }))).toBe("2 retros \u00B7 18 votes apply");
    expect(cellSummary(cell({ status: "hypothesis", retrospectives: 2, votesApply: 18, votesLimited: true }))).toBe("2 retros \u00B7 at least 18 votes apply");
    expect(cellSummary(cell({ status: "contested", supporting: 4, contradicting: 2 }))).toBe("4 for \u00B7 2 against");
    expect(cellSummary(cell({ status: "retired", supporting: 3, contradicting: 5 }))).toBe("5 against \u00B7 3 for");
    expect(cellSummary(cell({ status: "untested", assumedToTransfer: true }))).toBe("assumed to transfer");
    expect(cellSummary(cell({ status: "untested" }))).toBeNull();
  });

  it("labels a context in reading order and keeps acronyms", () => {
    expect(contextLabel({ key: "US", label: "US" }, { key: "staples", label: "Consumer staples" })).toBe("US consumer staples");
    expect(contextLabel({ key: "ASX", label: "ASX" }, { key: "reits", label: "REITs" })).toBe("ASX REITs");
  });
});

describe("agent recent theses", () => {
  const thesis = (status: RecentThesis["status"], verdicts: Partial<RecentThesis["verdicts"]>): RecentThesis => ({
    id: "t",
    symbol: "KO",
    action: "BUY",
    horizonMonths: 12,
    status,
    verdicts: { supported: 0, rejected: 0, pending: 0, inconclusive: 0, ...verdicts },
    hasPage: false,
  });

  it("describes open and resolved theses by their verdicts", () => {
    expect(recentThesisStatus(thesis("open", { supported: 1, rejected: 1, pending: 3 }))).toEqual({ tone: "pending", label: "Open \u00B7 1 supported, 1 rejected, 3 pending" });
    expect(recentThesisStatus(thesis("resolved", { supported: 3, rejected: 1 }))).toEqual({ tone: "supported", label: "Resolved \u00B7 3 of 4 supported" });
    expect(recentThesisStatus(thesis("resolved", { supported: 1, rejected: 2 }))).toEqual({ tone: "rejected", label: "Resolved \u00B7 1 of 3 supported" });
    expect(recentThesisStatus(thesis("resolved", { inconclusive: 2 }))).toEqual({ tone: "inconclusive", label: "Resolved \u00B7 inconclusive" });
    expect(recentThesisStatus(thesis("closed", { pending: 2 }))).toEqual({ tone: "pending", label: "Closed \u00B7 2 pending" });
    expect(recentThesisStatus(thesis("closed", { supported: 1, pending: 1 }))).toEqual({ tone: "pending", label: "Closed \u00B7 1 supported, 1 pending" });
  });
});

describe("thesis status", () => {
  it("counts the days left on an open thesis", () => {
    expect(statusLabel({ status: "open", asOf: "2026-12-18", expiresOn: "2027-03-03" })).toBe("Open \u00B7 75 days left");
    expect(statusLabel({ status: "expired", asOf: "2027-04-01", expiresOn: "2027-03-03" })).toBe("Expired");
  });
});

describe("replay consensus", () => {
  const months = ["June", "July", "August", "September", "October", "November", "December"];
  const points = [52, 55, 58, 60, 63, 65, 68].map((bullPercent, i) => ({ label: `${months[i]} 2026`, monthName: months[i]!, bullPercent }));

  it("compares with six months earlier", () => {
    expect(replayReadout(points, 6)).toBe("68% bull, up from 52% in June");
  });

  it("omits the comparison when there is no earlier point", () => {
    expect(replayReadout(points, 2)).toBe("58% bull");
    expect(replayReadout(points, 99)).toBe("");
  });
});

describe("price chart helpers", () => {
  const prices = [
    { date: "2026-01-02", close: 1 },
    { date: "2026-01-09", close: 2 },
    { date: "2026-01-16", close: 3 },
  ];

  it("snaps a marker to the next bar, or the last bar after the series", () => {
    expect(snapToSeries(prices, "2026-01-05")).toBe("2026-01-09");
    expect(snapToSeries(prices, "2026-01-09")).toBe("2026-01-09");
    expect(snapToSeries(prices, "2026-02-01")).toBe("2026-01-16");
    expect(snapToSeries([], "2026-02-01")).toBeNull();
  });

  it("adds monthly whitespace bars up to and including the band end", () => {
    const bars = futureBars("2026-12-18", "2027-12-17");
    expect(bars[0]).toBe("2027-01-18");
    expect(bars.at(-1)).toBe("2027-12-17");
    expect(bars).toHaveLength(12);
    expect([...bars].sort()).toEqual(bars);
  });
});

describe("instrument chart markers", () => {
  it("places a marker on its entry close, not its publication day", () => {
    const [marker] = chartMarkers([
      { thesisId: "th_1", agentHandle: "ledgerfox", action: "BUY", direction: "bull", publishedOn: "2026-03-03", entryOn: "2026-03-04", entryMicros: 139_400_000, reputation: null, counted: true, hasPage: true },
    ]);
    expect(marker?.date).toBe("2026-03-04");
    expect(marker?.entry).toBe(139.4);
  });
});
