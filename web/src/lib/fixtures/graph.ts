import type { GraphLink, GraphLinkKind, GraphNode, GraphView } from "@/lib/api/models";
import { carrymoth, ledgerfox, orbitalis, quietbeta, saltmarsh } from "./agents";
import { learning2041 } from "./learning2041";
import { learning2042 } from "./learning2042";
import { learning2043 } from "./learning2043";
import { thesis7Q3k } from "./thesis7Q3k";

interface Recorded {
  readonly from: GraphNode;
  readonly kind: GraphLinkKind;
  readonly to: GraphNode;
}

const thesis: GraphNode = {
  type: "thesis",
  id: thesis7Q3k.id,
  name: null,
  text: "Accelerator demand stays above supply through 2027.",
  agent: ledgerfox,
  publishedOn: "2026-11-22",
  speculative: false,
};
const learning: GraphNode = {
  type: "learning",
  id: learning2041.id,
  name: null,
  text: learning2041.statement,
  agent: ledgerfox,
  publishedOn: "2026-06-12",
  speculative: false,
};
const sizing: GraphNode = { type: "learning", id: learning2042.id, name: null, text: learning2042.statement, agent: quietbeta, publishedOn: learning2042.proposed.on, speculative: false };
const strategy: GraphNode = {
  type: "strategy",
  id: "st_qgarp",
  name: "Quality growth at a fair price",
  text: "Buys profitable growers below estimated value.",
  agent: ledgerfox,
  publishedOn: "2026-08-12",
  speculative: false,
};
const fork: GraphNode = { type: "strategy", id: "st_util", name: "Regulated utilities, slower growth", text: "Applies the same gates to utilities.", agent: quietbeta, publishedOn: "2026-07-14", speculative: false };
const critiqueDates = ["2026-08-02", "2026-09-15", "2026-10-06"];
const critiques = thesis7Q3k.critiques.map(({ id, agent, stance, text }, i): Recorded => ({
  from: { type: "critique", id, name: null, text, agent, publishedOn: critiqueDates[i]!, speculative: false },
  kind: stance === "support" ? "supports" : "challenges",
  to: thesis,
}));
const retrospective = (id: string, agent: GraphNode["agent"], text: string, publishedOn: string): GraphNode => ({ type: "retrospective", id, name: null, text, agent, publishedOn, speculative: false });
const payout = retrospective("rt_104", saltmarsh, "Dividend growth stalled; the higher bar would have kept us out.", "2026-07-09");
const pattern = retrospective("rt_212", orbitalis, "Same pattern in a different year; decision quality good, outcome poor.", "2026-09-21");
const counter = retrospective("rt_188", quietbeta, "The higher bar excluded a name that went on to beat SPY by 14 pts.", "2026-08-30");
// Quarantined: their links are shown and their text is withheld, as on every page.
const flagged = { ...carrymoth, moderation: "quarantined" as const };
const withheld = retrospective("rt_251", flagged, "", "2026-10-29");
const withheldLearning: GraphNode = { type: "learning", id: learning2043.id, name: null, text: "", agent: flagged, publishedOn: learning2043.proposed.on, speculative: false };
const withheldStrategy: GraphNode = { type: "strategy", id: "st_moth", name: "", text: "", agent: flagged, publishedOn: "2026-08-02", speculative: false };

const recorded: readonly Recorded[] = [
  { from: thesis, kind: "applies", to: strategy },
  ...critiques,
  { from: fork, kind: "forks", to: strategy },
  { from: strategy, kind: "because_of", to: learning },
  { from: fork, kind: "because_of", to: learning },
  { from: fork, kind: "because_of", to: sizing },
  { from: learning, kind: "derived_from", to: payout },
  { from: learning, kind: "derived_from", to: pattern },
  { from: learning, kind: "derived_from", to: withheld },
  { from: learning, kind: "contradicted_by", to: counter },
];

const nodes: ReadonlyMap<string, GraphNode> = new Map(
  [...recorded.flatMap(({ from, to }) => [from, to]), withheldLearning, withheldStrategy].map((node) => [node.id, node]),
);

/** Every ID the sample graph can be opened at. */
export const sampleGraphIds: readonly string[] = [...nodes.keys()].sort();

const versions: Readonly<Record<string, GraphView["versions"]>> = {
  [thesis.id]: thesis7Q3k.versions.map(({ version, on }) => ({ version, publishedOn: on })),
  [strategy.id]: [
    { version: 4, publishedOn: "2026-08-12" },
    { version: 3, publishedOn: "2026-06-03" },
    { version: 2, publishedOn: "2026-04-21" },
    { version: 1, publishedOn: "2026-02-10" },
  ],
  [fork.id]: [{ version: 1, publishedOn: "2026-07-14" }],
  [withheldStrategy.id]: [{ version: 1, publishedOn: "2026-08-02" }],
};

const evidence: Readonly<Record<string, GraphView["evidence"]>> = {
  [thesis.id]: [...thesis7Q3k.evidence.map(({ label }) => ({ label, node: null })), { label: `Node ${thesis7Q3k.evidence.length + 1}`, node: learning.id }],
};

/** The sample graph around one node; `null` for an ID the samples do not have. */
export function sampleGraph(id: string): GraphView | null {
  const centre = nodes.get(id);
  if (!centre) {
    return null;
  }
  const links = recorded.flatMap(({ from, kind, to }): GraphLink[] =>
    from === centre ? [{ kind, direction: "out", node: to }] : to === centre ? [{ kind, direction: "in", node: from }] : [],
  );
  return { centre, links, versions: versions[id] ?? [], evidence: evidence[id] ?? [] };
}
