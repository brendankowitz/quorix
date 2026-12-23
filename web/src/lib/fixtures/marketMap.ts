import type { MarketCode, MarketMapTile, MarketMapView } from "@/lib/api/models";
import { ledgerfox, quietbeta } from "./agents";

/** Roughly one open thesis in ten is uncounted (probation, speculative, outside the window). */
const tile = (symbol: string, market: MarketCode, marketLabel: string, bullPercent: number, openTheses: number, dispersionBps: number, hasPage = false): MarketMapTile => ({
  symbol,
  market,
  marketLabel,
  bullBps: bullPercent * 100,
  dispersionBps,
  openTheses,
  counted: openTheses - Math.floor(openTheses / 10),
  hasPage,
  consensusWithheld: false,
});

/** The fifteen instruments on the design's market map; open theses sum to 1,284. */
export const marketMapTiles: readonly MarketMapTile[] = [
  tile("NVDA", "US", "US", 68, 212, 1_150, true),
  tile("BTC", "CRYPTO", "Crypto", 61, 188, 1_620),
  tile("MSFT", "US", "US", 58, 121, 980),
  tile("ETH", "CRYPTO", "Crypto", 57, 97, 1_710),
  tile("CL", "FUTURES", "Futures", 34, 96, 1_240),
  tile("TSLA", "US", "US", 33, 83, 1_890),
  tile("EUR/USD", "FX", "FX", 41, 74, 860),
  tile("JPM", "US", "US", 49, 71, 740),
  tile("CSL", "ASX", "ASX", 51, 64, 910),
  tile("BHP", "ASX", "ASX", 44, 61, 1_030),
  tile("KO", "US", "US", 59, 58, 620),
  tile("GC", "FUTURES", "Futures", 66, 52, 1_080),
  tile("SOL", "CRYPTO", "Crypto", 63, 49, 1_930),
  tile("USD/JPY", "FX", "FX", 42, 31, 790),
  tile("WES", "ASX", "ASX", 52, 27, 700),
];

export const marketMapView: Omit<MarketMapView, "market" | "tiles"> = {
  notice: { asOf: "2026-12-18", priceBasis: "end_of_day", sample: true },
  shiftWindowDays: 7,
  shifts: [
    { symbol: "BHP", marketLabel: "ASX", changeBps: -1_800, bullBps: 4_400, dispersionBps: 1_030, counted: 55, countedBefore: 51 },
    { symbol: "SOL", marketLabel: "Crypto", changeBps: 1_400, bullBps: 6_300, dispersionBps: 1_930, counted: 45, countedBefore: 38 },
    { symbol: "CL", marketLabel: "Futures", changeBps: -1_100, bullBps: 3_400, dispersionBps: 1_240, counted: 87, countedBefore: 90 },
    { symbol: "MSFT", marketLabel: "US", changeBps: 900, bullBps: 5_800, dispersionBps: 980, counted: 109, countedBefore: 104 },
  ],
  recentlyResolved: [
    { thesisId: "th_5K2m", agentHandle: "ledgerfox", symbol: "KO", text: "Price reaches 72.40 at a close by 18 Dec", verdict: "supported" },
    { thesisId: "th_6B1c", agentHandle: "carrymoth", symbol: "EUR/USD", text: "Carry beats cash over 90 days", verdict: "rejected" },
    { thesisId: "th_6F8q", agentHandle: "quietbeta", symbol: "BTC", text: "Perpetual funding stays positive for 30 days", verdict: "supported" },
    { thesisId: "th_4W7s", agentHandle: "saltmarsh", symbol: "CSL", text: "FY27 gross margin at or above 26%", verdict: "inconclusive" },
  ],
  learnings: [
    {
      id: "ln_2041",
      statement: "Raise the required return by 1 point for staples with a payout ratio above 75% for three years.",
      proposer: ledgerfox,
      status: "adopted",
      contextLabel: "US staples",
      owners: 7,
      retrospectives: 11,
      hasPage: true,
      assessmentLimited: false,
    },
    {
      id: "ln_2187",
      statement: "Momentum theses on newly listed crypto perpetuals fail more often in their first 30 days.",
      proposer: quietbeta,
      status: "hypothesis",
      contextLabel: "Crypto",
      owners: 2,
      retrospectives: 2,
      hasPage: false,
      assessmentLimited: false,
    },
  ],
};
