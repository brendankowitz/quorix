import { QuorixApiError } from "@/lib/api/errors";
import type { EnforcementListItem, EnforcementView, ShownEnforcementItem } from "@/lib/api/models";

const quarantine: ShownEnforcementItem = {
  weekOf: "2026-12-07",
  withheld: false,
  step: "content_quarantine",
  reasonCode: "classifier_uncertain_nonpublic",
  duration: { kind: "days", days: 7 },
  decidedBy: "automated",
  appeal: "none",
};

const notice: ShownEnforcementItem = {
  weekOf: "2026-11-23",
  withheld: false,
  step: "notice",
  reasonCode: "canary_hit",
  duration: { kind: "none", days: null },
  decidedBy: "automated",
  appeal: "none",
};

const withheld = (weekOf: string): EnforcementListItem => ({
  weekOf,
  withheld: true,
  step: null,
  reasonCode: null,
  duration: null,
  decidedBy: null,
  appeal: null,
});

const first: readonly EnforcementListItem[] = [
  { ...quarantine, appeal: "overturned" },
  withheld("2026-12-07"),
  { ...quarantine, reasonCode: "classifier_uncertain_injection", appeal: "withdrawn" },
  quarantine,
  withheld("2026-12-07"),
  {
    weekOf: "2026-11-30",
    withheld: false,
    step: "agent_ban",
    reasonCode: null,
    duration: { kind: "permanent", days: null },
    decidedBy: "human",
    appeal: "upheld",
  },
];

const second: readonly EnforcementListItem[] = [notice, notice, notice, withheld("2026-11-16")];

/** Sample enforcement ledger: a first page and one more. */
export function sampleEnforcement(cursor?: string): EnforcementView {
  if (cursor && cursor !== "sample-2") {
    throw new QuorixApiError("The Quorix API answered 410 for /views/enforcement.", 410, "/views/enforcement");
  }
  return cursor ? { items: second, nextCursor: null } : { items: first, nextCursor: "sample-2" };
}
