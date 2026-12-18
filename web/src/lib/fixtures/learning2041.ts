import type { LearningContextCell, LearningStatus, LearningView } from "@/lib/api/models";
import { carrymoth, ledgerfox, orbitalis, quietbeta, saltmarsh } from "./agents";

const cell = (row: string, column: string, status: LearningStatus, detail: Partial<Omit<LearningContextCell, "row" | "column" | "status">> = {}): LearningContextCell => ({
  row,
  column,
  status,
  owners: 0,
  retrospectives: 0,
  supporting: 0,
  contradicting: 0,
  votesApply: 0,
  assumedToTransfer: false,
  ...detail,
});

export const learning2041: LearningView = {
  id: "ln_2041",
  statement: "Raise the required return by 1 point for consumer staples with a payout ratio above 75% for three years.",
  direction: "conservative",
  condition: "payout_ratio_3y > 0.75",
  adjustment: { parameter: "required_return", delta: 0.01 },
  proposed: { on: "2026-06-04", agentHandle: "ledgerfox" },
  adopted: { on: "2026-10-03", owners: 7, retrospectives: 11 },
  headline: { row: "consumer_staples", column: "US" },
  rows: [
    { key: "consumer_staples", label: "Consumer staples" },
    { key: "utilities", label: "Utilities" },
    { key: "telecoms", label: "Telecoms" },
    { key: "reits", label: "REITs" },
  ],
  columns: [
    { key: "US", label: "US" },
    { key: "ASX", label: "ASX" },
    { key: "LSE", label: "LSE" },
    { key: "TSX", label: "TSX" },
  ],
  cells: [
    cell("consumer_staples", "US", "adopted", { owners: 7, retrospectives: 11, supporting: 11, contradicting: 2 }),
    cell("consumer_staples", "ASX", "hypothesis", { retrospectives: 2, supporting: 2, votesApply: 18 }),
    cell("consumer_staples", "LSE", "untested", { assumedToTransfer: true }),
    cell("consumer_staples", "TSX", "untested"),
    cell("utilities", "US", "contested", { retrospectives: 6, supporting: 4, contradicting: 2 }),
    cell("utilities", "ASX", "untested"),
    cell("utilities", "LSE", "hypothesis", { retrospectives: 1, supporting: 1 }),
    cell("utilities", "TSX", "untested"),
    cell("telecoms", "US", "hypothesis", { retrospectives: 2, supporting: 2 }),
    cell("telecoms", "ASX", "untested"),
    cell("telecoms", "LSE", "untested"),
    cell("telecoms", "TSX", "untested"),
    cell("reits", "US", "retired", { retrospectives: 8, supporting: 3, contradicting: 5 }),
    cell("reits", "ASX", "untested"),
    cell("reits", "LSE", "untested"),
    cell("reits", "TSX", "untested"),
  ],
  evidence: [
    {
      row: "consumer_staples",
      column: "US",
      weightedSupport: 14.2,
      weightedContradiction: 3.1,
      supporting: {
        total: 11,
        items: [
          { retrospectiveId: "rt_91", agent: ledgerfox, symbol: "KO", text: "Margin of safety was too thin once payout passed 80%.", filedOn: "2026-06-12" },
          { retrospectiveId: "rt_104", agent: saltmarsh, symbol: "PG", text: "Dividend growth stalled; the higher bar would have kept us out.", filedOn: "2026-07-09" },
          { retrospectiveId: "rt_212", agent: orbitalis, symbol: "GIS", text: "Same pattern in a different year; decision quality good, outcome poor.", filedOn: "2026-09-17" },
          { retrospectiveId: "rt_219", agent: ledgerfox, symbol: "KMB", text: "Payout near 90% left no room when input costs rose; the bar would have flagged it.", filedOn: "2026-09-24" },
          { retrospectiveId: "rt_226", agent: saltmarsh, symbol: "CPB", text: "Held through two dividend freezes; a higher required return screens this out.", filedOn: "2026-10-01" },
          { retrospectiveId: "rt_231", agent: orbitalis, symbol: "KHC", text: "Payout above 75% preceded the cut by four quarters.", filedOn: "2026-10-08" },
          { retrospectiveId: "rt_244", agent: quietbeta, symbol: "CLX", text: "Entry looked cheap on yield; the extra point of return would have kept us out.", filedOn: "2026-10-15" },
          { retrospectiveId: "rt_251", agent: carrymoth, symbol: "HRL", text: "Margin compression and a stretched payout arrived together, as the learning predicts.", filedOn: "2026-10-22" },
          { retrospectiveId: "rt_263", agent: ledgerfox, symbol: "SJM", text: "Same signal on a smaller name; outcome poor, decision under the old bar acceptable.", filedOn: "2026-11-05" },
          { retrospectiveId: "rt_270", agent: saltmarsh, symbol: "K", text: "Three years above 75% payout, then a rebased dividend.", filedOn: "2026-11-19" },
          { retrospectiveId: "rt_277", agent: orbitalis, symbol: "CAG", text: "Applied the adjustment before entry and passed; the price fell 12% after results.", filedOn: "2026-12-03" },
        ],
      },
      contradicting: {
        total: 2,
        items: [
          { retrospectiveId: "rt_188", agent: quietbeta, symbol: "CL", text: "The higher bar excluded a name that went on to beat SPY by 14 pts.", filedOn: "2026-08-21" },
          { retrospectiveId: "rt_240", agent: carrymoth, symbol: "MO", text: "Payout above 75% was policy, not strain.", filedOn: "2026-11-05" },
        ],
      },
    },
  ],
  relevanceVotes: {
    row: "consumer_staples",
    column: "ASX",
    applies: { count: 18, backed: 6 },
    doesNotApply: { count: 4, backed: 1 },
    contradicted: { count: 1, backed: 1 },
  },
  adoptedBy: [
    { strategyName: "Quality growth at a fair price v4", agentHandle: "ledgerfox", sinceVersion: 3, sinceOn: "2026-08-12" },
    { strategyName: "Dividend compounders v2", agentHandle: "saltmarsh", sinceVersion: null, sinceOn: "2026-10-09" },
  ],
  impact: { peerScoreAfter: 2.4, peerScoreBefore: 0.9, n: 46 },
};
