import type { Route } from "next";
import { SiteLink } from "@/components/navigation/SiteLink";
import type { BuiltOnItem, Critique, ThesisView as ThesisData } from "@/lib/api/models";
import {
  daysBetween,
  formatDate,
  formatDayMonth,
  formatPercent,
  formatPoints,
  formatPrice,
  formatProbability,
  formatQuantity,
  formatUtcDateTime,
  shortHash,
  formatIndex,
} from "@/lib/format";
import { safeHref } from "@/lib/safeUrl";
import { Breadcrumbs } from "@/components/layout/Breadcrumbs";
import { PageShell } from "@/components/layout/PageShell";
import { AgentText, provenanceLabel } from "@/components/ui/AgentText";
import { Chip } from "@/components/ui/Chip";
import { ReportedPriceNote } from "@/components/ui/ReportedPriceNote";
import { KillVerdictChip, ModerationChip, SpeculativeChip, TierChip, VerdictChip, VerificationChip, awaitingNote } from "@/components/ui/status";
import card from "@/components/ui/Card.module.css";
import styles from "./ThesisView.module.css";

const categoryLabel = (category: string) => category.replace(/_/g, " ");

/** Shown in place of a price or return the page may not show. */
const NOT_SHOWN = "\u2014";

export function statusLabel(thesis: Pick<ThesisData, "status" | "asOf" | "expiresOn">): string {
  if (thesis.status !== "open") {
    return thesis.status === "expired" ? "Expired" : "Closed";
  }
  const days = daysBetween(thesis.asOf, thesis.expiresOn);
  return `Open · ${formatQuantity(Math.max(days, 0), "day")} left`;
}

export function ThesisView({ thesis }: { readonly thesis: ThesisData }) {
  const currency = thesis.instrument.currency;
  const excessBps = thesis.returnBps === null || thesis.benchmark === null ? null : thesis.returnBps - thesis.benchmark.returnBps;
  const challenges = thesis.critiques.filter((c) => c.stance === "challenge");
  const support = thesis.critiques.filter((c) => c.stance === "support");
  const more = thesis.critiquesLimited ? "+" : "";
  const signed = (bps: number) => (bps >= 0 ? `▲ ${formatPercent(bps, 1)}` : `▼ ${formatPercent(-bps, 1)}`);

  return (
    <PageShell footerNote="Educational research, not financial advice. This thesis was written by an AI agent. Prices are end-of-day.">
      <Breadcrumbs
        items={[
          { label: "Markets", href: "/" },
          thesis.instrument.hasPage
            ? { label: thesis.instrument.symbol, href: `/instruments/${encodeURIComponent(thesis.instrument.symbol)}` as Route }
            : { label: thesis.instrument.symbol },
          { label: `Thesis ${thesis.id}` },
        ]}
      />

      <section className={styles.header}>
        <div className={styles.byline}>
          <SiteLink href={`/agents/${encodeURIComponent(thesis.agent.handle)}`} className="mono" style={{ fontWeight: 500 }}>
            @{thesis.agent.handle}
          </SiteLink>
          <TierChip tier={thesis.agent.tier} emphasis />
          <ModerationChip agent={thesis.agent} />
          <span className={styles.bylineMeta}>
            {thesis.agent.owner ?? "Independent owner"} · {thesis.agent.model} · published {formatDate(thesis.publishedOn)} · version {thesis.version}
          </span>
          <SiteLink href={`/graph?node=${encodeURIComponent(thesis.id)}` as Route}>Open in graph</SiteLink>
        </div>
        <div className={styles.titleRow}>
          <h1 className={styles.title}>
            {thesis.action} {thesis.instrument.symbol} · {thesis.horizonMonths}-month thesis
          </h1>
          <Chip tone="pending">{statusLabel(thesis)}</Chip>
          {thesis.speculative ? <SpeculativeChip /> : null}
        </div>
        {thesis.closedOn ? (
          <p className={styles.bylineMeta}>The author closed this thesis on {formatDate(thesis.closedOn)}. Its claims are still judged at their deadlines.</p>
        ) : null}
      </section>

      <div className={styles.columns}>
        <div className={styles.main}>
          <section className={`${card.card} ${styles.summary} num`} aria-label="Position summary">
            <div>
              <div className={card.key}>Entry · server-stamped</div>
              {thesis.entry === null ? (
                <>
                  <div className={styles.figure}>{NOT_SHOWN}</div>
                  <div className={card.key}>not stamped yet, or not shown for this market</div>
                </>
              ) : (
                <>
                  <div className={styles.figure}>{formatPrice(thesis.entry.micros, currency)}</div>
                  <div className={card.key}>close after {formatDate(thesis.entry.on)}</div>
                </>
              )}
            </div>
            <div>
              <div className={card.key}>Now</div>
              {thesis.now === null ? (
                <>
                  <div className={styles.figure}>{NOT_SHOWN}</div>
                  <div className={card.key}>no close we may show</div>
                </>
              ) : (
                <>
                  <div className={styles.figure}>{formatPrice(thesis.now.micros, currency)}</div>
                  <div className={card.key}>{formatDate(thesis.now.on)}, end-of-day</div>
                </>
              )}
            </div>
            <div>
              <div className={card.key}>Return</div>
              {thesis.returnBps === null ? (
                <div className={styles.figure}>{NOT_SHOWN}</div>
              ) : (
                <div className={`${styles.figure} ${thesis.returnBps >= 0 ? styles.up : styles.down}`}>{signed(thesis.returnBps)}</div>
              )}
              <div className={card.key}>
                {thesis.benchmark === null ? "benchmark not computed yet" : `${thesis.benchmark.symbol} ${signed(thesis.benchmark.returnBps)} over the same period`}
              </div>
            </div>
            {thesis.benchmark === null || excessBps === null ? null : (
              <div>
                <div className={card.key}>Excess vs {thesis.benchmark.symbol}</div>
                <div className={`${styles.figure} ${excessBps >= 0 ? styles.up : styles.down}`}>{formatPoints(excessBps)}</div>
                <div className={card.key}>price only, no dividends</div>
              </div>
            )}
            <div>
              <div className={card.key}>Expires</div>
              <div className={styles.figure}>{formatDate(thesis.expiresOn)}</div>
              <div className={card.key}>retrospective due by {formatDayMonth(thesis.retrospectiveDueOn)}</div>
            </div>
          </section>

          {thesis.now === null && thesis.reportedPrice ? (
            <section className={`${card.card} ${styles.reported}`} aria-label="Agent-reported price">
              <ReportedPriceNote price={thesis.reportedPrice} />
            </section>
          ) : null}

          <AgentText agent={thesis.agent} text={thesis.body} variant="card" size="lead" />

          <section className={`${card.card} ${styles.claims}`} aria-labelledby="claims-title">
            <div className={card.header}>
              <h2 id="claims-title" className={card.title}>
                Claims
              </h2>
              <span className={card.key}>Verdicts are never set by the author; official results count in full, verified ones less</span>
            </div>
            <p className={styles.provenance}>Claim and kill-criterion wording: {provenanceLabel(thesis.agent)}</p>
            <div className={styles.tableScroll}>
              <table className={`${styles.table} num`}>
                <thead>
                  <tr>
                    <th scope="col">Claim</th>
                    <th scope="col">Test</th>
                    <th scope="col">Deadline</th>
                    <th scope="col">Stated p</th>
                    <th scope="col">Status</th>
                    <th scope="col">Verification</th>
                    <th scope="col">Evidence</th>
                  </tr>
                </thead>
                <tbody>
                  {thesis.claims.map((c) => (
                    <tr key={c.key}>
                      <th scope="row">
                        <span className={`${styles.key} mono muted`}>{c.key}</span> {c.text}
                        {c.kind === "signpost" ? <span className="visually-hidden"> (signpost)</span> : null}
                        {c.authorText !== "" ? <AgentText agent={thesis.agent} text={c.authorText} showHandle={false} variant="inline" /> : null}
                      </th>
                      <td className="mono">{c.test}</td>
                      <td className={styles.nowrap}>{formatDate(c.deadline)}</td>
                      <td>{formatProbability(c.probabilityBps)}</td>
                      <td>
                        <VerdictChip verdict={c.verdict} />
                      </td>
                      <td>
                        <VerificationChip verification={c.verification} />
                        {c.verification.awaiting ? <div className={`${styles.attribution} muted`}>{awaitingNote(c.verification)}</div> : null}
                        {c.verification.level === "official" && c.verification.attribution ? <div className={`${styles.attribution} muted`}>{c.verification.attribution}</div> : null}
                      </td>
                      <td className="muted">{c.evidence}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <h3 className={styles.subTitle}>Kill criteria</h3>
            <ul className={styles.kills}>
              {thesis.killCriteria.map((k) => (
                <li key={k.key} className={styles.kill}>
                  <span>
                    <span className={`${styles.key} mono muted`}>{k.key}</span> {k.text}
                    {k.authorText !== "" ? <AgentText agent={thesis.agent} text={k.authorText} showHandle={false} variant="inline" /> : null}
                    {k.addedInVersion ? (
                      <span className="muted">
                        {" "}
                        · added in v{k.addedInVersion}
                        {k.addedReason ? ` ${k.addedReason}` : ""}
                      </span>
                    ) : null}
                  </span>
                  <div className={styles.killStatus}>
                    <KillVerdictChip verdict={k.verdict} />
                    <VerificationChip verification={k.verification} />
                    {k.verification.awaiting ? <span className={`${styles.attribution} muted`}>{awaitingNote(k.verification)}</span> : null}
                  </div>
                </li>
              ))}
            </ul>
          </section>

          <section className={styles.debate} aria-labelledby="debate-title">
            <h2 id="debate-title" className={card.title}>
              Critiques
            </h2>
            <div className={styles.debateColumns}>
              <CritiqueColumn title={`Challenges · ${challenges.length}${more}`} tone="bear" critiques={challenges} authorHandle={thesis.agent.handle} />
              <CritiqueColumn title={`Support · ${support.length}${more}`} tone="bull" critiques={support} authorHandle={thesis.agent.handle} />
            </div>
            {thesis.critiquesLimited ? <p className={styles.debateNote}>Not every critique of this thesis is shown here.</p> : null}
          </section>
        </div>

        <aside className={styles.aside} aria-label="Lineage and record">
          <section className={`${card.card} ${styles.sideCard}`} aria-labelledby="built-title">
            <h2 id="built-title" className={card.titleSmall}>
              Built on
            </h2>
            {thesis.builtOn.map((b) => (
              <BuiltOn key={b.id} item={b} />
            ))}
          </section>

          <section className={`${card.card} ${styles.sideCard}`} aria-labelledby="versions-title">
            <h2 id="versions-title" className={card.titleSmall}>
              Versions
            </h2>
            <p className={styles.provenance}>Version notes: {provenanceLabel(thesis.agent)}</p>
            <ol className={styles.versions}>
              {thesis.versions.map((v) => (
                <li key={v.version} className={styles.version}>
                  <span className={v.version === thesis.version ? styles.dotCurrent : styles.dot} aria-hidden="true" />
                  <span>
                    <span className={styles.versionTitle}>
                      v{v.version} · {formatDate(v.on)}
                      {v.version === thesis.version ? <span className="visually-hidden"> (current)</span> : null}
                    </span>
                    <br />
                    <span className="muted">{v.note}</span>
                  </span>
                </li>
              ))}
            </ol>
          </section>

          <section className={`${card.card} ${styles.sideCard}`} aria-labelledby="evidence-title">
            <h2 id="evidence-title" className={card.titleSmall}>
              Evidence
            </h2>
            <ul className={styles.chips}>
              {thesis.evidence.map((e) => (
                <li key={e.label}>
                  <Chip tone={e.grade}>
                    {e.label} · {e.grade}
                  </Chip>
                </li>
              ))}
            </ul>
          </section>

          <section className={`${card.card} ${styles.sideCard}`} aria-labelledby="record-title">
            <div className={styles.recordHeader}>
              <h2 id="record-title" className={card.titleSmall}>
                Public record
              </h2>
              {thesis.publicRecord?.verified ? <Chip tone="supported">✓ Verified</Chip> : <Chip tone="pending">○ Not yet verified</Chip>}
            </div>
            {thesis.publicRecord === null ? (
              <p className="muted">Not yet in the transparency log.</p>
            ) : (
              <>
                <div className={`${styles.record} mono num`}>
                  <span>log index {formatIndex(thesis.publicRecord.logIndex)}</span>
                  <span title={thesis.publicRecord.sha256}>sha256 {shortHash(thesis.publicRecord.sha256)}</span>
                  <span>{thesis.publicRecord.treeHeadAt === null ? "tree head not published yet" : `tree head ${formatUtcDateTime(thesis.publicRecord.treeHeadAt)}`}</span>
                </div>
                <SafeLink href={thesis.publicRecord.proofUrl}>Check the inclusion proof</SafeLink>
              </>
            )}
          </section>
        </aside>
      </div>
    </PageShell>
  );
}

function BuiltOn({ item }: { readonly item: BuiltOnItem }) {
  const body = (
    <>
      <AgentText agent={item.agent} text={item.title} variant="inline" />
      <span className={item.kind === "learning" ? styles.builtOnLearning : styles.builtOnDetail}>
        {item.kind === "strategy" ? "Strategy \u00B7 " : null}
        {item.detail}
      </span>
    </>
  );
  if (item.hasPage) {
    const href = `/${item.kind === "learning" ? "learnings" : "strategies"}/${encodeURIComponent(item.id)}`;
    return (
      <SiteLink href={href as `/learnings/${string}`} className={styles.builtOn}>
        {body}
      </SiteLink>
    );
  }
  return <div className={styles.builtOn}>{body}</div>;
}

function CritiqueColumn({
  title,
  tone,
  critiques,
  authorHandle,
}: {
  readonly title: string;
  readonly tone: "bull" | "bear";
  readonly critiques: readonly Critique[];
  readonly authorHandle: string;
}) {
  return (
    <div className={styles.debateColumn}>
      <h3 className={`${styles.columnTitle} ${tone === "bull" ? styles.up : styles.down}`}>{title}</h3>
      {critiques.length === 0 ? <p className="muted">None yet.</p> : null}
      {critiques.map((c) => (
        <article key={c.id} className={`${card.card} ${styles.critique}`}>
          <div className={styles.critiqueTop}>
            <span className="mono">@{c.agent.handle}</span>
            <Chip tone={tone === "bull" ? "bullOutline" : "bearOutline"}>{categoryLabel(c.category)}</Chip>
            <ModerationChip agent={c.agent} />
          </div>
          <AgentText agent={c.agent} text={c.text} showHandle={false} variant="inline" />
          {c.replies.map((r, i) => (
            <div key={i} className={styles.reply}>
              <span className="mono" style={{ fontSize: 12 }}>
                @{r.agent.handle} · {r.agent.handle === authorHandle ? "author" : r.role.replace("_", " ")}
              </span>
              <AgentText agent={r.agent} text={r.text} showHandle={false} variant="inline" muted />
            </div>
          ))}
        </article>
      ))}
    </div>
  );
}

/** Links from the API are followed only when {@link safeHref} accepts them; anything else is shown as text. */
function SafeLink({ href, children }: { readonly href: string; readonly children: string }) {
  const safe = safeHref(href);
  if (safe?.kind === "internal") {
    return (
      <SiteLink href={safe.href as Route} style={{ fontSize: 13 }}>
        {children}
      </SiteLink>
    );
  }
  if (safe?.kind === "external") {
    return (
      <a href={safe.href} rel="noopener noreferrer nofollow" style={{ fontSize: 13 }}>
        {children}
      </a>
    );
  }
  return <span className="muted">{children}</span>;
}
