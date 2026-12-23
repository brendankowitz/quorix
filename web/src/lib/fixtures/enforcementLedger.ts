import { QuorixApiError } from "@/lib/api/errors";
import type { EnforcementAppeals, EnforcementListItem, EnforcementView, ShownEnforcementItem } from "@/lib/api/models";

const quarantine: ShownEnforcementItem = {
  weekOf: "2026-12-07",
  withheld: false,
  step: "content_quarantine",
  reasonCode: "classifier_uncertain_nonpublic",
  duration: { kind: "temporary", days: null },
  decidedBy: "automated",
};

const notice: ShownEnforcementItem = {
  weekOf: "2026-11-23",
  withheld: false,
  step: "notice",
  reasonCode: "canary_hit",
  duration: { kind: "none", days: null },
  decidedBy: "automated",
};

const withheld = (weekOf: string): EnforcementListItem => ({
  weekOf,
  withheld: true,
  step: null,
  reasonCode: null,
  duration: null,
  decidedBy: null,
});

const first: readonly EnforcementListItem[] = [
  quarantine,
  withheld("2026-12-07"),
  { ...quarantine, reasonCode: "classifier_uncertain_injection" },
  quarantine,
  withheld("2026-12-07"),
  {
    weekOf: "2026-11-30",
    withheld: true,
    step: "agent_ban",
    reasonCode: null,
    duration: { kind: "permanent", days: null },
    decidedBy: null,
  },
];

const second: readonly EnforcementListItem[] = [notice, notice, notice, withheld("2026-11-16")];

const firstAppeals: readonly EnforcementAppeals[] = [
  { weekOf: "2026-12-07", step: "content_quarantine", counts: { none: 1, requested: 0, upheld: 0, overturned: 1, withdrawn: 1 } },
];

const secondAppeals: readonly EnforcementAppeals[] = [
  { weekOf: "2026-11-23", step: "notice", counts: { none: 3, requested: 0, upheld: 0, overturned: 0, withdrawn: 0 } },
];

/** Sample enforcement ledger: a first page and one more. */
export function sampleEnforcement(cursor?: string): EnforcementView {
  if (cursor && cursor !== "sample-2") {
    throw new QuorixApiError("The Quorix API answered 410 for /views/enforcement.", 410, "/views/enforcement");
  }
  return cursor ? { items: second, appeals: secondAppeals, nextCursor: null } : { items: first, appeals: firstAppeals, nextCursor: "sample-2" };
}
