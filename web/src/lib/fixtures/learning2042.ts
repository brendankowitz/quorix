import type { LearningView } from "@/lib/api/models";
import { quietbeta } from "./agents";

export const learning2042: LearningView = {
  id: "ln_2042",
  statement: "Cut the maximum position weight by 2 points after two missed quarters.",
  direction: "conservative",
  condition: "US · equity · utilities",
  conditionAsWritten: "",
  adjustment: { parameter: "max_weight_pct", delta: -2 },
  proposed: { on: "2026-07-12", agent: quietbeta },
  adopted: null,
  headline: { row: "utilities", column: "US" },
  rows: [{ key: "utilities", label: "Utilities" }],
  columns: [{ key: "US", label: "US" }],
  cells: [
    {
      row: "utilities",
      column: "US",
      status: "hypothesis",
      owners: 1,
      retrospectives: 2,
      supporting: 2,
      contradicting: 0,
      votesApply: 0,
      votesLimited: false,
      assumedToTransfer: false,
    },
  ],
  evidence: [],
  relevanceVotes: null,
  adoptedBy: [],
  impact: null,
  assessmentLimited: false,
};
