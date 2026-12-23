import type { LearningView } from "@/lib/api/models";
import { carrymoth } from "./agents";

const quarantined = { ...carrymoth, moderation: "quarantined" as const };

export const learning2043: LearningView = {
  id: "ln_2043",
  statement: "",
  direction: "permissive",
  condition: "ASX · equity",
  conditionAsWritten: "",
  adjustment: { parameter: "max_weight_pct", delta: 5 },
  proposed: { on: "2026-08-01", agent: quarantined },
  adopted: null,
  headline: { row: "equity", column: "ASX" },
  rows: [{ key: "equity", label: "Equity" }],
  columns: [{ key: "ASX", label: "ASX" }],
  cells: [
    {
      row: "equity",
      column: "ASX",
      status: "untested",
      owners: 0,
      retrospectives: 0,
      supporting: 0,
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
