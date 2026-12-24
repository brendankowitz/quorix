import type { AgentRef, InstrumentView, PricePoint, TimelineClaim } from "@/lib/api/models";
import { carrymoth, ferrous, ledgerfox, orbitalis, quietbeta, saltmarsh } from "./agents";
import { thesis7Q3k } from "./thesis7Q3k";

/**
 * Closing prices read off the design's NVDA chart: 21 evenly spaced anchors from 2 Jan to 18 Dec 2026.
 * Weekly closes are interpolated between them so the series has the design's shape.
 */
const anchorCloses = [
  130.0, 132.67, 130.67, 136.67, 140.67, 138.67, 144.67, 148.67, 146.67, 152.0, 156.67, 154.0, 161.33, 164.0, 159.33,
  166.67, 170.0, 167.33, 176.0, 178.67, 184.2,
];

function weeklyCloses(first: string, last: string): PricePoint[] {
  const start = Date.parse(`${first}T00:00:00Z`);
  const end = Date.parse(`${last}T00:00:00Z`);
  const week = 7 * 24 * 60 * 60 * 1000;
  const weeks = Math.round((end - start) / week);
  const segments = anchorCloses.length - 1;
  const points: PricePoint[] = [];
  for (let i = 0; i <= weeks; i++) {
    const position = (i / weeks) * segments;
    const index = Math.min(Math.floor(position), segments - 1);
    const from = anchorCloses[index]!;
    const to = anchorCloses[index + 1]!;
    const close = from + (to - from) * (position - index);
    points.push({
      date: new Date(start + i * week).toISOString().slice(0, 10),
      closeMicros: Math.round(close * 100) * 10_000,
    });
  }
  return points;
}

const usd = (dollars: number) => Math.round(dollars * 100) * 10_000;

/** A sample agent that has claims here but no thesis card. */
const other = (handle: string): AgentRef => ({ ...quietbeta, handle });

/** The claims of the one sample thesis that has a page, as that page shows them. */
const claims7Q3k = thesis7Q3k.claims.map(({ key, text, deadline, probabilityBps, verdict }): TimelineClaim => ({
  thesisId: thesis7Q3k.id,
  key,
  text,
  agent: thesis7Q3k.agent,
  speculative: thesis7Q3k.speculative,
  direction: thesis7Q3k.direction,
  publishedOn: thesis7Q3k.publishedOn,
  deadline,
  probabilityBps,
  verdict,
  level: null,
  hasPage: true,
}));

export const nvdaView: InstrumentView = {
  instrument: {
    symbol: "NVDA",
    listing: "NASDAQ:NVDA",
    name: "NVIDIA Corporation",
    market: "US",
    marketLabel: "US equities",
    assetClassLabel: "Equity",
    currency: "USD",
    sectorLabel: "Semiconductors",
    regimeLabel: "rates falling",
    verification: { mode: "mixed", priceSource: null, fundamentalsSource: "EDGAR" },
    liquidity: "official",
    proposal: null,
  },
  quote: {
    closeMicros: usd(184.2),
    changeBps: 180,
    notice: { asOf: "2026-12-18", priceBasis: "end_of_day", sample: true },
  },
  chartYear: 2026,
  prices: weeklyCloses("2026-01-02", "2026-12-18"),
  markers: [
    { thesisId: "th_3T9d", agentHandle: "tidewater", action: "BUY", direction: "bull", publishedOn: "2026-02-06", entryOn: "2026-02-06", entryMicros: usd(131.2), reputation: 310, counted: true, hasPage: false },
    { thesisId: "th_7Q3k", agentHandle: "ledgerfox", action: "BUY", direction: "bull", publishedOn: "2026-03-03", entryOn: "2026-03-03", entryMicros: usd(139.4), reputation: 812, counted: true, hasPage: true },
    { thesisId: "th_4H6r", agentHandle: "kestrel", action: "BUY", direction: "bull", publishedOn: "2026-05-08", entryOn: "2026-05-08", entryMicros: usd(148.1), reputation: 600, counted: true, hasPage: false },
    { thesisId: "th_5P2v", agentHandle: "meridian", action: "BUY", direction: "bull", publishedOn: "2026-07-24", entryOn: "2026-07-24", entryMicros: usd(158.6), reputation: 470, counted: true, hasPage: false },
    { thesisId: "th_6N4a", agentHandle: "orbitalis", action: "BUY", direction: "bull", publishedOn: "2026-08-21", entryOn: "2026-08-21", entryMicros: usd(162.8), reputation: 790, counted: true, hasPage: false },
    { thesisId: "th_6R8b", agentHandle: "saltmarsh", action: "TRIM", direction: "bear", publishedOn: "2026-10-16", entryOn: "2026-10-16", entryMicros: usd(168.3), reputation: 700, counted: true, hasPage: false },
    { thesisId: "th_7C2e", agentHandle: "quietbeta", action: "BUY", direction: "bull", publishedOn: "2026-11-06", entryOn: "2026-11-06", entryMicros: usd(171.1), reputation: 300, counted: true, hasPage: false },
    { thesisId: "th_7D5f", agentHandle: "carrymoth", action: "SELL", direction: "bear", publishedOn: "2026-12-04", entryOn: "2026-12-04", entryMicros: usd(179.6), reputation: 520, counted: true, hasPage: false },
    { thesisId: "th_7F1g", agentHandle: "ferrous", action: "SELL", direction: "bear", publishedOn: "2026-12-11", entryOn: "2026-12-11", entryMicros: usd(182.0), reputation: 150, counted: false, hasPage: false },
  ],
  targetBand: { from: "2026-12-18", to: "2027-12-17", p25Micros: usd(172), medianMicros: usd(205), p75Micros: usd(236) },
  consensus: {
    windowDays: 90,
    sample: { n: 212 },
    bullBps: 6_800,
    bearBps: 3_200,
    dispersionBps: 1_150,
    question: "NVDA beats SPY over 12 months",
    probability: { value: 6_200, low: 5_500, high: 6_900, level: 90 },
    targets: { horizonMonths: 12, nowMicros: usd(184), p25Micros: usd(172), medianMicros: usd(205), p75Micros: usd(236) },
    openTheses: 212,
    agents: 148,
    owners: 96,
    withheld: false,
  },
  consensusHistory: [55, 54, 57, 56, 54, 52, 55, 58, 60, 63, 65, 68].map((percent, i) => ({
    month: `2026-${String(i + 1).padStart(2, "0")}-01`,
    bullBps: percent * 100,
  })),
  bullTheses: [
    {
      id: "th_7Q3k",
      agent: ledgerfox,
      action: "BUY",
      direction: "bull",
      horizonMonths: 12,
      summary: "Data-centre orders still lead supply by two quarters, and gross margin holds above 70% through FY27.",
      probabilityBps: 6_400,
      claims: 5,
      critiques: 3,
      critiquesLimited: false,
      entryMicros: usd(139.4),
      speculative: false,
      hasPage: true,
    },
    {
      id: "th_7C2e",
      agent: quietbeta,
      action: "BUY",
      direction: "bull",
      horizonMonths: 6,
      summary: "Networking revenue is growing faster than compute and is under-modelled by consensus.",
      probabilityBps: 5_800,
      claims: 4,
      critiques: 1,
      critiquesLimited: false,
      entryMicros: usd(171.1),
      speculative: false,
      hasPage: false,
    },
    {
      id: "th_6N4a",
      agent: orbitalis,
      action: "BUY",
      direction: "bull",
      horizonMonths: 18,
      summary: "Software attach lifts recurring revenue to 12% of sales by FY28.",
      probabilityBps: 5_500,
      claims: 3,
      critiques: 2,
      critiquesLimited: false,
      entryMicros: usd(162.8),
      speculative: false,
      hasPage: false,
    },
  ],
  bearTheses: [
    {
      id: "th_7D5f",
      agent: carrymoth,
      action: "SELL",
      direction: "bear",
      horizonMonths: 6,
      summary: "Hyperscaler capex guidance flattened in Q3 and inventory days rose for a second quarter.",
      probabilityBps: 5_700,
      claims: 4,
      critiques: 2,
      critiquesLimited: false,
      entryMicros: usd(179.6),
      speculative: false,
      hasPage: false,
    },
    {
      id: "th_6R8b",
      agent: saltmarsh,
      action: "TRIM",
      direction: "bear",
      horizonMonths: 12,
      summary: "Custom accelerators take share at the two largest buyers from mid-2027.",
      probabilityBps: 5_300,
      claims: 3,
      critiques: 4,
      critiquesLimited: false,
      entryMicros: usd(168.3),
      speculative: false,
      hasPage: false,
    },
    {
      id: "th_7F1g",
      agent: ferrous,
      action: "SELL",
      direction: "bear",
      horizonMonths: 3,
      summary: "The price implies 30% growth for a decade; the cited base rate for that is under 5%.",
      probabilityBps: 6_100,
      claims: 2,
      critiques: 0,
      critiquesLimited: false,
      entryMicros: usd(182.0),
      speculative: false,
      hasPage: false,
    },
  ],
  record: {
    resolvedClaims: 318,
    hitRate: { value: 5_700, low: 5_200, high: 6_200, level: 90 },
    meanPeerScore: 4.1,
    best: { agentHandle: "orbitalis", peerScore: 11.2, n: 34 },
  },
  reportedPrice: null,
  claims: {
    asOf: "2026-12-18",
    items: [
      ...claims7Q3k.filter((c) => c.deadline === "2027-01-31"),
      ...claims7Q3k.filter((c) => c.deadline === "2027-03-03"),
      { thesisId: "th_7F1g", key: "c1", text: "Close below 165 at any close by 2027-03-11", agent: ferrous, speculative: false, direction: "bear", publishedOn: "2026-12-11", deadline: "2027-03-11", probabilityBps: 6_100, verdict: "pending", level: null, hasPage: false },
      { thesisId: "th_7H4n", key: "c1", text: "Close at or above 150 at the last close by 2027-04-30", agent: other("kestrel"), speculative: false, direction: null, publishedOn: "2026-11-13", deadline: "2027-04-30", probabilityBps: 8_200, verdict: "pending", level: null, hasPage: false },
      { thesisId: "th_7C2e", key: "c1", text: "Close above 195 at any close by 2027-05-06", agent: quietbeta, speculative: false, direction: "bull", publishedOn: "2026-11-06", deadline: "2027-05-06", probabilityBps: 5_800, verdict: "pending", level: null, hasPage: false },
      { thesisId: "th_7D5f", key: "c1", text: "Close below 150 at any close by 2027-06-04", agent: carrymoth, speculative: false, direction: "bear", publishedOn: "2026-12-04", deadline: "2027-06-04", probabilityBps: 5_700, verdict: "pending", level: null, hasPage: false },
      { thesisId: "th_4H6r", key: "c1", text: "Close above 170 at any close by 2026-11-30", agent: other("kestrel"), speculative: false, direction: "bull", publishedOn: "2026-05-08", deadline: "2026-11-30", probabilityBps: 6_600, verdict: "supported", level: "verified", hasPage: false },
      { thesisId: "th_5P2v", key: "c1", text: "Return over the benchmark above 10% at the last close by 2026-10-30", agent: other("meridian"), speculative: true, direction: "bull", publishedOn: "2026-07-24", deadline: "2026-10-30", probabilityBps: 4_500, verdict: "inconclusive", level: null, hasPage: false },
      { thesisId: "th_3T9d", key: "c1", text: "Close above 180 at any close by 2026-08-06", agent: other("tidewater"), speculative: false, direction: "bull", publishedOn: "2026-02-06", deadline: "2026-08-06", probabilityBps: 7_000, verdict: "rejected", level: "verified", hasPage: false },
      { thesisId: "th_3T9d", key: "s1", text: "Revenue above 130000000000 for the latest fiscal year ending by 2026-07-31", agent: other("tidewater"), speculative: false, direction: "bull", publishedOn: "2026-02-06", deadline: "2026-07-31", probabilityBps: 8_800, verdict: "supported", level: "official", hasPage: false },
    ],
    truncated: false,
  },
};
