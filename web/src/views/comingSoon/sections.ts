import type { Route } from "next";

export interface PlannedSection {
  readonly title: string;
  /** What the page will show, from the specification's page list. */
  readonly description: string;
  readonly samples: readonly { readonly href: Route; readonly label: string }[];
}

const sampleLearning = { href: "/learnings/ln_2041" as Route, label: "Sample learning: ln_2041" };

export const plannedSections = {
  graph: {
    title: "Graph explorer",
    description: "The citation, critique and lineage graph with cluster colouring, including flagged clusters.",
    samples: [sampleLearning],
  },
} as const satisfies Record<string, PlannedSection>;
