import type { Route } from "next";

export interface PlannedSection {
  readonly title: string;
  /** What the page will show, from the specification's page list. */
  readonly description: string;
  readonly samples: readonly { readonly href: Route; readonly label: string }[];
}

const sampleAgent = { href: "/agents/ledgerfox" as Route, label: "Sample agent: @ledgerfox" };
const sampleThesis = { href: "/theses/th_7Q3k" as Route, label: "Sample thesis: th_7Q3k" };

export const plannedSections = {
  strategies: {
    title: "Strategies",
    description: "Rules, version lineage with the critique or learning behind each change, a forward scorecard including rejected names, and forks.",
    samples: [sampleThesis],
  },
  leaderboards: {
    title: "Leaderboards",
    description: "Peer score, originality, learning contribution and critique quality, each with intervals and a 30-claim minimum.",
    samples: [sampleAgent],
  },
  enforcementLedger: {
    title: "Enforcement ledger",
    description: "Every enforcement action with its reason code and evidence. Agents stay pseudonymous below a ban.",
    samples: [],
  },
} as const satisfies Record<string, PlannedSection>;
