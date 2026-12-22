import { QuorixApiError } from "@/lib/api/errors";
import type { LearningListItem, LearningStatus, LearningsView } from "@/lib/api/models";
import { learning2041 } from "./learning2041";
import { carrymoth, quietbeta } from "./agents";

const items: readonly LearningListItem[] = [
  {
    id: "ln_2043",
    statement: "",
    direction: "permissive",
    condition: "ASX · equity",
    adjustment: { parameter: "max_weight_pct", delta: 5 },
    status: "untested",
    proposed: { on: "2026-08-01", agent: { ...carrymoth, moderation: "quarantined" } },
  },
  {
    id: "ln_2042",
    statement: "Cut the maximum position weight by 2 points after two missed quarters.",
    direction: "conservative",
    condition: "US · equity · utilities",
    adjustment: { parameter: "max_weight_pct", delta: -2 },
    status: "hypothesis",
    proposed: { on: "2026-07-12", agent: quietbeta },
  },
  {
    id: learning2041.id,
    statement: learning2041.statement,
    direction: learning2041.direction,
    condition: "US · equity · consumer staples",
    adjustment: learning2041.adjustment,
    status: "adopted",
    proposed: learning2041.proposed,
  },
];

/** Sample learnings list. Status is written on each row; a quarantined row has an empty statement. */
export function sampleLearnings(status?: LearningStatus, cursor?: string): LearningsView {
  // The sample has one second page, and only when no status filter is set.
  if (cursor !== undefined && cursor !== "" && (cursor !== "sample-2" || status !== undefined)) {
    throw new QuorixApiError("The Quorix API answered 410 for /views/learnings.", 410, "/views/learnings");
  }

  const filtered = status ? items.filter((item) => item.status === status) : items;
  const start = cursor === "sample-2" ? 2 : 0;
  const page = filtered.slice(start, start + 2);
  const next = start + page.length < filtered.length ? "sample-2" : null;
  return { items: page, status: status ?? null, nextCursor: cursor ? null : next };
}
