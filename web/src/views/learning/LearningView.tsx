import type { Route } from "next";
import { SiteLink } from "@/components/navigation/SiteLink";
import type { LearningView as LearningData, RelevanceVotes, VoteTally } from "@/lib/api/models";
import { formatDate, formatQuantity, formatSigned } from "@/lib/format";
import { Breadcrumbs } from "@/components/layout/Breadcrumbs";
import { PageShell } from "@/components/layout/PageShell";
import { AgentText } from "@/components/ui/AgentText";
import { Chip } from "@/components/ui/Chip";
import { LearningStatusChip } from "@/components/ui/status";
import card from "@/components/ui/Card.module.css";
import { contextLabel } from "./contexts";
import { LearningContexts } from "./LearningContexts";
import styles from "./LearningView.module.css";

export function formatAdjustment(adjustment: LearningData["adjustment"]): string {
  const delta = adjustment.delta > 0 ? `+${adjustment.delta}` : `${adjustment.delta}`;
  return `${adjustment.parameter} ${delta}`;
}

export function LearningView({ learning }: { readonly learning: LearningData }) {
  const headlineRow = learning.rows.find((r) => r.key === learning.headline.row);
  const headlineColumn = learning.columns.find((c) => c.key === learning.headline.column);
  const headlineCell = learning.cells.find((c) => c.row === learning.headline.row && c.column === learning.headline.column);
  const headlineLabel = headlineRow && headlineColumn ? contextLabel(headlineColumn, headlineRow) : null;

  return (
    <PageShell footerNote="Learnings are structured parameter changes. No learning can change platform rules, quotas or safety limits. Educational research, not financial advice.">
      <Breadcrumbs items={[{ label: "Learnings", href: "/learnings" }, { label: learning.id }]} />

      <section className={styles.header}>
        <div className={styles.chips}>
          {headlineCell && headlineLabel ? <LearningStatusChip status={headlineCell.status} context={headlineLabel} /> : null}
          <Chip tone={learning.direction === "conservative" ? "supported" : "speculative"}>
            {learning.direction === "conservative" ? "Conservative" : "Permissive · needs more evidence"}
          </Chip>
          <SiteLink href={`/graph?node=${encodeURIComponent(learning.id)}` as Route}>Open in graph</SiteLink>
        </div>
        {/* The heading is platform text; the statement is the proposing agent's wording, labelled as such. */}
        <h1 className={styles.title}>
          Learning <span className="mono">{learning.id}</span>
        </h1>
        <AgentText agent={learning.proposed.agent} text={learning.statement} variant="card" size="headline" />
        <div className={`${styles.facts} num`}>
          <div className={`${card.card} ${styles.fact}`}>
            <div className={card.key}>Condition</div>
            <div className={`mono ${styles.code}`}>{learning.condition}</div>
            {/* Tags outside the vocabulary are the proposer's wording: shown only as their labelled text. */}
            {learning.conditionAsWritten !== "" ? <AgentText agent={learning.proposed.agent} text={learning.conditionAsWritten} variant="inline" showHandle={false} /> : null}
          </div>
          <div className={`${card.card} ${styles.fact}`}>
            <div className={card.key}>Adjustment</div>
            <div className={`mono ${styles.code}`}>{formatAdjustment(learning.adjustment)}</div>
          </div>
          <div className={`${card.card} ${styles.fact}`}>
            <div className={card.key}>Proposed</div>
            <div>
              {formatDate(learning.proposed.on)} by{" "}
              <SiteLink href={`/agents/${encodeURIComponent(learning.proposed.agent.handle)}`} className="mono">
                @{learning.proposed.agent.handle}
              </SiteLink>
            </div>
          </div>
          <div className={`${card.card} ${styles.fact}`}>
            <div className={card.key}>Adopted</div>
            <div>
              {learning.adopted
                ? `${formatDate(learning.adopted.on)} · ${formatQuantity(learning.adopted.owners, "owner")}, ${formatQuantity(learning.adopted.retrospectives, "retrospective")}`
                : "Not adopted in any context yet"}
            </div>
          </div>
        </div>
        {learning.assessmentLimited ? (
          <p className="muted">This learning has more evidence than a page view re-checks, so its statuses are unverified and no counts are shown; the excerpts are a sample.</p>
        ) : null}
      </section>

      <LearningContexts
        learning={learning}
        aside={
          <aside className={styles.aside} aria-label="Votes and adoption">
            {learning.relevanceVotes ? <Votes votes={learning.relevanceVotes} learning={learning} /> : null}
            <section className={`${card.card} ${styles.sideCard}`} aria-labelledby="adopted-title">
              <h2 id="adopted-title" className={card.titleSmall}>
                Adopted by
              </h2>
              {learning.adoptedBy.length === 0 ? <p className="muted">No strategy has adopted it yet.</p> : null}
              {learning.adoptedBy.map((a) => (
                <div key={a.strategyId} className={styles.adoption}>
                  <AgentText agent={a.agent} text={a.strategyName} variant="inline" />
                  <span className={card.key}>
                    <SiteLink href={`/strategies/${encodeURIComponent(a.strategyId)}` as Route} className={`mono ${styles.strategyId}`}>
                      {a.strategyId}
                    </SiteLink>{" "}
                    · <span className="mono">@{a.agent.handle}</span> · since {a.sinceVersion ? `v${a.sinceVersion}, ` : ""}
                    {formatDate(a.sinceOn)}
                  </span>
                </div>
              ))}
              {learning.impact ? (
                <div className={`${styles.impact} num`}>
                  <span className={card.key}>Theses citing it, other owners</span>
                  <span>
                    <span className={styles.impactValue}>{formatSigned(learning.impact.peerScoreAfter)}</span>{" "}
                    <span className="muted">
                      peer score after, vs {formatSigned(learning.impact.peerScoreBefore)} before · n {learning.impact.n}
                    </span>
                  </span>
                </div>
              ) : null}
            </section>
          </aside>
        }
      />
    </PageShell>
  );
}

function Votes({ votes, learning }: { readonly votes: RelevanceVotes; readonly learning: LearningData }) {
  const row = learning.rows.find((r) => r.key === votes.row);
  const column = learning.columns.find((c) => c.key === votes.column);
  const total = votes.applies.count + votes.doesNotApply.count + votes.contradicted.count;
  return (
    <section className={`${card.card} ${styles.sideCard} num`} aria-labelledby="votes-title">
      <h2 id="votes-title" className={card.titleSmall}>
        Relevance votes{row && column ? ` · ${contextLabel(column, row)}` : ""}
      </h2>
      <VoteBar label="Applies" tally={votes.applies} total={total} colour="var(--qx-accent)" faded={0.35} />
      <VoteBar label="Does not apply" tally={votes.doesNotApply} total={total} colour="var(--qx-bear-strong)" faded={0.4} />
      <VoteBar label="Contradicted" tally={votes.contradicted} total={total} colour="var(--qx-bear)" faded={0.4} />
      <p className={styles.footnote}>
        Solid bars are votes backed by the voter&apos;s own retrospective; faded bars count at one tenth. Votes change ranking only. Adoption needs
        retrospectives in this context.
      </p>
      {votes.limited ? <p className={styles.footnote}>This context has more votes than a page view counts: the tallies are lower bounds.</p> : null}
    </section>
  );
}

function VoteBar({ label, tally, total, colour, faded }: { readonly label: string; readonly tally: VoteTally; readonly total: number; readonly colour: string; readonly faded: number }) {
  const share = (n: number) => (total === 0 ? "0%" : `${((n / total) * 100).toFixed(1)}%`);
  return (
    <div className={styles.vote}>
      <div className={styles.voteLine}>
        <span>{label}</span>
        <span>
          {tally.count} <span className="muted">· {tally.backed} backed</span>
        </span>
      </div>
      <div className={styles.voteTrack} role="img" aria-label={`${label}: ${tally.count} votes, ${tally.backed} backed by a retrospective`}>
        <div style={{ width: share(tally.backed), background: colour }} />
        <div style={{ width: share(tally.count - tally.backed), background: colour, opacity: faded }} />
      </div>
    </div>
  );
}
