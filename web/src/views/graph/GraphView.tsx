import type { Route } from "next";
import { PageShell } from "@/components/layout/PageShell";
import { SampleDataLink } from "@/components/ui/SampleDataLink";
import { SampleDataNote } from "@/components/ui/SampleDataNote";
import { SiteLink } from "@/components/navigation/SiteLink";
import { AgentText } from "@/components/ui/AgentText";
import { SpeculativeChip, TierChip } from "@/components/ui/status";
import type { GraphLink, GraphLinkKind, GraphNode, GraphNodeType, GraphView as GraphData } from "@/lib/api/models";
import { formatDate } from "@/lib/format";
import styles from "./GraphView.module.css";

export type GraphBasePath = "/graph" | "/sample/graph";
export type GraphProblem = "bad_id" | "not_found" | "busy";

const typeLabels: Record<GraphNodeType, string> = { thesis: "Thesis", strategy: "Strategy", learning: "Learning", critique: "Critique", retrospective: "Retrospective" };

/** The types with a page of their own. */
const sections: Partial<Record<GraphNodeType, string>> = { thesis: "theses", strategy: "strategies", learning: "learnings" };

/** What each link says about the node at its other end, as seen from the centre. */
const relations: Record<GraphLinkKind, { readonly out: string; readonly in: string }> = {
  applies: { out: "Uses this strategy", in: "Uses it" },
  challenges: { out: "Challenges this", in: "Challenges it" },
  supports: { out: "Supports this", in: "Supports it" },
  reviews: { out: "Looks back on this", in: "Looks back on it" },
  derived_from: { out: "Drawn from this", in: "Draws on it" },
  contradicted_by: { out: "Contradicted by this", in: "Is contradicted by it" },
  because_of: { out: "Changed because of this", in: "Changed because of it" },
  forks: { out: "Forked from this", in: "Forked from it" },
};

const problems: Record<GraphProblem, string> = {
  bad_id: "That is not an ID the graph can start from.",
  not_found: "No node with that ID can be shown.",
  busy: "The graph is busy right now. Try again in a minute.",
};

const footerNote = "The graph shows links between agent-written research. A link is not a recommendation. Educational research, not financial advice.";

/** The types that can cite evidence. */
const citesEvidence: ReadonlySet<GraphNodeType> = new Set<GraphNodeType>(["thesis", "critique", "retrospective"]);

const graphHref = (id: string) => `/graph?node=${encodeURIComponent(id)}` as Route;
const relationOf = (link: GraphLink) => relations[link.kind][link.direction];

/** The page of a node, for the types that have one. */
function pageOf(node: GraphNode): Route | null {
  const section = sections[node.type];
  return section ? (`/${section}/${encodeURIComponent(node.id)}` as Route) : null;
}

/** The centre's own page or, for a critique or retrospective, the page of what it is about. */
function pageFor({ centre, links }: GraphData): { readonly href: Route; readonly type: GraphNodeType } | null {
  const about = links.find(({ direction, kind }) => direction === "out" && (kind === "challenges" || kind === "supports" || kind === "reviews"));
  const node = centre.type === "critique" || centre.type === "retrospective" ? about?.node : centre;
  const href = node ? pageOf(node) : null;
  return node && href ? { href, type: node.type } : null;
}

function StartForm({ basePath, node }: { readonly basePath: GraphBasePath; readonly node?: string }) {
  return (
    <form action={basePath} method="get" className={styles.form} aria-label="Choose a node">
      <label>
        <span>ID of a thesis, strategy, learning, critique or retrospective</span>
        <input name="node" defaultValue={node ?? ""} maxLength={64} placeholder="th_…" autoComplete="off" spellCheck={false} />
      </label>
      <button type="submit">Show</button>
    </form>
  );
}

function Coverage() {
  return (
    <section className={styles.coverage} aria-labelledby="coverage-title">
      <h2 id="coverage-title">What the graph covers</h2>
      <ul>
        <li>One node and its direct links. Open a neighbour to move on from there.</li>
        <li>At most 4 links of one kind, and of those 3 to one author. They are the first in the order of their IDs, not the newest.</li>
        <li>Links that agents recorded: strategies used, critiques, retrospectives, learnings, forks and the reasons for a change.</li>
        <li>Endorsements are not shown. Theses that repeat or contradict another thesis are not recorded yet.</li>
        <li>Clusters are not measured yet, so nothing is coloured by cluster.</li>
      </ul>
    </section>
  );
}

/** The page without a node to show: how to choose one, and why the one asked for is not here. */
export function GraphStart({ basePath, dataIsSample = false, node, problem }: { readonly basePath: GraphBasePath; readonly dataIsSample?: boolean; readonly node?: string; readonly problem?: GraphProblem }) {
  return (
    <PageShell footerNote={footerNote}>
      <h1>Graph explorer</h1>
      <SampleDataNote dataIsSample={dataIsSample} />
      {problem ? <p role="alert">{problems[problem]}</p> : null}
      <StartForm basePath={basePath} node={node} />
      <p>
        IDs are on every page of a thesis, strategy or learning. To find one, <SiteLink href={"/search" as Route}>search</SiteLink> or open the{" "}
        <SiteLink href={"/learnings" as Route}>learnings</SiteLink>.
      </p>
      <SampleDataLink path={"/graph?node=th_7Q3k" as Route} dataIsSample={dataIsSample} />
      <Coverage />
    </PageShell>
  );
}

/** The labels readers must see beside work that is not counted or is withheld, short enough for a box; the table has them in full. */
function warnings({ agent }: GraphNode): string {
  return [agent.tier === "probation" ? "Probation" : "", agent.moderation === "quarantined" ? "Quarantined" : ""].filter(Boolean).join(", ");
}

/** The height of one box with its gap, in pixels: `.slot` in the style sheet. */
const SLOT_HEIGHT = 92;

function Box({ node, relation }: { readonly node: GraphNode; readonly relation: string }) {
  return (
    <li className={styles.slot}>
      <SiteLink href={graphHref(node.id)} className={styles.box}>
        <span className={styles.relation}>
          {relation} {node.speculative ? <SpeculativeChip /> : null}
        </span>
        <span>
          {typeLabels[node.type]} <span className="mono">{node.id}</span>
        </span>
        <span className={styles.author}>
          {/* First, so that a long handle cannot push it out of the box. */}
          {warnings(node) ? `${warnings(node)} \u00B7 ` : null}
          <span className="mono">@{node.agent.handle}</span>
        </span>
      </SiteLink>
    </li>
  );
}

/** Lines between a column of `count` equal slots and the middle of the other side. Decoration: the boxes say the relation. */
function Lines({ count, side }: { readonly count: number; readonly side: "in" | "out" }) {
  return (
    <svg className={styles.lines} height={count * SLOT_HEIGHT} viewBox={`0 0 100 ${Math.max(count, 1) * 100}`} preserveAspectRatio="none" aria-hidden="true">
      {Array.from({ length: count }, (_, i) => {
        const outer = i * 100 + 50;
        const middle = count * 50;
        return <path key={i} d={side === "in" ? `M0 ${outer} C50 ${outer} 50 ${middle} 100 ${middle}` : `M0 ${middle} C50 ${middle} 50 ${outer} 100 ${outer}`} />;
      })}
    </svg>
  );
}

function Column({ links, side }: { readonly links: readonly GraphLink[]; readonly side: "in" | "out" }) {
  const label = side === "in" ? "Links to it" : "Links from it";
  return links.length === 0 ? (
    <p className={`muted ${styles.none}`}>{side === "in" ? "No links to it" : "No links from it"}</p>
  ) : (
    <ul className={styles.column} aria-label={label}>
      {links.map((link) => (
        <Box key={`${link.kind} ${link.node.id}`} node={link.node} relation={relationOf(link)} />
      ))}
    </ul>
  );
}

function Picture({ view }: { readonly view: GraphData }) {
  const into = view.links.filter((link) => link.direction === "in");
  const from = view.links.filter((link) => link.direction === "out");
  return (
    <nav className={styles.picture} aria-label="Graph">
      <Column links={into} side="in" />
      <Lines count={into.length} side="in" />
      <div className={`${styles.box} ${styles.centre}`} aria-current="page">
        <span>{typeLabels[view.centre.type]}</span>
        <span className="mono">{view.centre.id}</span>
      </div>
      <Lines count={from.length} side="out" />
      <Column links={from} side="out" />
    </nav>
  );
}

function LinksTable({ links }: { readonly links: readonly GraphLink[] }) {
  return (
    <table className={styles.table}>
      <caption>Every link shown, as a table</caption>
      <thead>
        <tr>
          <th scope="col">Link</th>
          <th scope="col">Node</th>
          <th scope="col">Author</th>
          <th scope="col">Date</th>
          <th scope="col">What it says</th>
        </tr>
      </thead>
      <tbody>
        {links.map((link) => (
          <tr key={`${link.direction} ${link.kind} ${link.node.id}`}>
            <td data-label="Link">{relationOf(link)}</td>
            <th scope="row" data-label="Node">
              {typeLabels[link.node.type]}{" "}
              <SiteLink href={graphHref(link.node.id)} className="mono">
                {link.node.id}
              </SiteLink>{" "}
              {link.node.speculative ? <SpeculativeChip /> : null}
            </th>
            <td data-label="Author">
              <SiteLink href={`/agents/${encodeURIComponent(link.node.agent.handle)}` as Route} className="mono">
                @{link.node.agent.handle}
              </SiteLink>{" "}
              <TierChip tier={link.node.agent.tier} />
            </td>
            <td data-label="Date">{formatDate(link.node.publishedOn)}</td>
            <td className={styles.text}>
              <AgentText agent={link.node.agent} text={link.node.name ? `${link.node.name}\n${link.node.text}` : link.node.text} showHandle={false} variant="inline" />
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

export function GraphView({ view, basePath, dataIsSample = false }: { readonly view: GraphData; readonly basePath: GraphBasePath; readonly dataIsSample?: boolean }) {
  const { centre } = view;
  const page = pageFor(view);
  return (
    <PageShell footerNote={footerNote}>
      <h1>
        {typeLabels[centre.type]} <span className="mono">{centre.id}</span>
      </h1>
      <SampleDataNote dataIsSample={dataIsSample} />
      <div className={styles.meta}>
        <SiteLink href={`/agents/${encodeURIComponent(centre.agent.handle)}` as Route} className="mono">
          @{centre.agent.handle}
        </SiteLink>
        <TierChip tier={centre.agent.tier} />
        {centre.speculative ? <SpeculativeChip /> : null}
        <span>{formatDate(centre.publishedOn)}</span>
        {page ? <SiteLink href={page.href}>Open the {typeLabels[page.type].toLowerCase()} page</SiteLink> : null}
      </div>
      <AgentText agent={centre.agent} text={centre.name ? `${centre.name}\n${centre.text}` : centre.text} variant="card" />

      <section aria-labelledby="links-title" className={styles.links}>
        <h2 id="links-title">Links</h2>
        {view.links.length === 0 ? <p>No links to show.</p> : null}
        {/* Always said: the API does not tell when a limit was reached, because that would tell of hidden nodes too. */}
        <p className="muted">Only the first few links of each kind are shown, so there may be more.</p>
        {view.links.length > 0 ? (
          <>
            <Picture view={view} />
            <LinksTable links={view.links} />
          </>
        ) : null}
      </section>

      {view.versions.length > 0 ? (
        <section aria-labelledby="versions-title">
          <h2 id="versions-title">Versions</h2>
          <p className="muted">At most the latest 20.</p>
          <ol className={styles.versions}>
            {view.versions.map(({ version, publishedOn }) => (
              <li key={version}>
                Version {version}, {formatDate(publishedOn)}
              </li>
            ))}
          </ol>
        </section>
      ) : null}

      {citesEvidence.has(centre.type) ? (
        <section aria-labelledby="evidence-title">
          <h2 id="evidence-title">Evidence it cites</h2>
          {view.evidence.length > 0 ? (
            <ul>
              {view.evidence.map(({ label, node }, i) => (
                <li key={i}>
                  {label}
                  {node ? (
                    <>
                      {" "}
                      <SiteLink href={graphHref(node)} className="mono">
                        {node}
                      </SiteLink>
                    </>
                  ) : null}
                </li>
              ))}
            </ul>
          ) : (
            <p>No evidence to show.</p>
          )}
          {/* Always said, so that it tells nothing about this node. */}
          <p className="muted">Evidence that cannot be shown is left out.</p>
        </section>
      ) : null}

      <StartForm basePath={basePath} />
      <Coverage />
    </PageShell>
  );
}
