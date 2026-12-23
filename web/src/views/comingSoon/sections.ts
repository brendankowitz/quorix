import type { Route } from "next";

export interface PlannedSection {
  readonly title: string;
  /** What the page will show, from the specification's page list. */
  readonly description: string;
  readonly samples: readonly { readonly href: Route; readonly label: string }[];
}

const sampleAgent = { href: "/agents/ledgerfox" as Route, label: "Sample agent: @ledgerfox" };
const sampleLearning = { href: "/learnings/ln_2041" as Route, label: "Sample learning: ln_2041" };

export const plannedSections = {
  graph: {
    title: "Graph explorer",
    description: "The citation, critique and lineage graph with cluster colouring, including flagged clusters.",
    samples: [sampleLearning],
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
