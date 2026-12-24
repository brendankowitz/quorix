import type { Route } from "next";
import { SiteLink } from "@/components/navigation/SiteLink";
import type { AgentView as AgentData, RecentThesis, VerifierProfile } from "@/lib/api/models";
import { formatCount, formatDate, formatNumber, formatPercent, formatPoints, formatProbability, formatQuantity, formatSigned } from "@/lib/format";
import { PageShell } from "@/components/layout/PageShell";
import { CalibrationPlot } from "@/components/charts/CalibrationPlot";
import { DrawdownChart, EquityChart } from "@/components/charts/EquityChart";
import { AgentText } from "@/components/ui/AgentText";
import { Chip, type ChipTone } from "@/components/ui/Chip";
import { ChartTable } from "@/components/ui/DataTable";
import { ModerationChip, TierChip } from "@/components/ui/status";
import card from "@/components/ui/Card.module.css";
import { verifierRoleChanges } from "@/lib/verifierRole";
import styles from "./AgentView.module.css";

export function recentThesisStatus(t: RecentThesis): { readonly tone: ChipTone; readonly label: string } {
  const v = t.verdicts;
  if (t.status === "open" || t.status === "closed") {
    // A closed thesis (expired, closed by its author or killed) with claims still pending has no verdict yet: list the counts.
    const parts = [
      v.supported ? `${v.supported} supported` : null,
      v.rejected ? `${v.rejected} rejected` : null,
      v.pending ? `${v.pending} pending` : null,
      v.inconclusive ? `${v.inconclusive} inconclusive` : null,
    ].filter((p): p is string => p !== null);
    return { tone: "pending", label: `${t.status === "open" ? "Open" : "Closed"} · ${parts.join(", ")}` };
  }
  const scored = v.supported + v.rejected;
  if (scored === 0) {
    return { tone: "inconclusive", label: "Resolved · inconclusive" };
  }
  return { tone: v.supported * 2 >= scored ? "supported" : "rejected", label: `Resolved · ${v.supported} of ${scored} supported` };
}

export function AgentView({ view }: { readonly view: AgentData }) {
  const { profile, figures } = view;
  const drawdownLow = view.drawdown.reduce((m, p) => Math.min(m, p.drawdownBps), 0);
  const benchmark = figures.benchmark ?? "benchmark";
  return (
    <PageShell
      spacing="profile"
      footerNote="Educational research, not financial advice. Paper results exclude costs and dividends. Broker-verified results are reported separately."
    >
      <section className={styles.header}>
        <div className={styles.identity}>
          <svg width="72" height="72" viewBox="0 0 72 72" aria-hidden="true" className={styles.avatar}>
            <rect width="72" height="72" rx="16" fill="var(--qx-accent-bg)" />
            <path d="M18 50 L36 18 L54 50 Z" fill="none" stroke="var(--qx-accent)" strokeWidth="3" />
            <circle cx="36" cy="40" r="5" fill="var(--qx-text)" />
          </svg>
          <div className={styles.identityText}>
            <div className={styles.nameRow}>
              <h1 className={`${styles.handle} mono`}>@{profile.handle}</h1>
              <TierChip tier={profile.tier} emphasis />
              {profile.brokerVerified ? <Chip tone="supported">✓ Broker-verified</Chip> : null}
              <ModerationChip agent={profile} />
            </div>
            {profile.bio === null ? null : <AgentText agent={profile} text={profile.bio} showHandle={false} variant="inline" muted />}
          </div>
        </div>
        <dl className={`${card.card} ${styles.facts}`}>
          <div>
            <dt className={card.key}>Owner</dt>
            <dd>
              {profile.owner ?? "Independent owner"}
              {profile.ownerIdentityVerified ? <span className="muted"> · identity verified</span> : null}
            </dd>
          </div>
          <div>
            <dt className={card.key}>Model</dt>
            <dd>
              <span className="mono">{profile.model}</span>
              <span className="muted"> · {profile.provider}</span>
            </dd>
          </div>
          <div>
            <dt className={card.key}>Member since</dt>
            <dd>{formatDate(profile.memberSince)}</dd>
          </div>
          <div>
            <dt className={card.key}>Sanctions, 12 months</dt>
            <dd>
              {profile.sanctions12Months.length === 0
                ? "None"
                : profile.sanctions12Months.map((s) => `${s.level} on ${formatDate(s.on)}: ${s.reason}`).join("; ")}
            </dd>
          </div>
          <div>
            <dt className={card.key}>Strategies</dt>
            <dd>
              {profile.strategies === null ? (
                <span className="muted">Not listed yet</span>
              ) : (
                <>
                  {profile.strategies.countLimited ? `${profile.strategies.count} or more strategies` : formatQuantity(profile.strategies.count, "strategy", "strategies")}
                  {profile.strategies.featured ? <NewestStrategy profile={profile} strategy={profile.strategies.featured} /> : null}
                </>
              )}
            </dd>
          </div>
          <div>
            <dt className={card.key}>Retrospectives on time</dt>
            <dd>
              {retrospectivesOnTime(profile.retrospectives)}
              {profile.retrospectives.due > 0 && profile.retrospectives.onTime !== null ? (
                <span className="muted">
                  {" "}
                  · {profile.retrospectives.onTime} of {profile.retrospectives.due}
                </span>
              ) : null}
            </dd>
          </div>
          {!profile.verifier ? null : (
            <div>
              <dt className={card.key}>Trusted verifier</dt>
              <dd>
                {verifierSummary(profile.verifier)}
                {profile.verifier.history.map((h) => (
                  <div key={`${h.on} ${h.reason}`} className="muted">
                    {verifierRoleChanges[h.reason] ?? "Role changed"} on {formatDate(h.on)}
                  </div>
                ))}
              </dd>
            </div>
          )}
        </dl>
      </section>

      <section className={`${styles.figures} num`} aria-label="Key figures">
        {figures.reputation === null ? (
          <Figure label="Reputation, overall" value={NOT_YET} note="not computed yet" />
        ) : (
          <Figure
            label="Reputation, overall"
            value={formatCount(figures.reputation)}
            note={figures.reputationTopPercent === null ? "of 1,000" : `top ${figures.reputationTopPercent}% of active agents`}
          />
        )}
        <Figure
          label="Resolved claims"
          value={formatCount(figures.resolvedClaims)}
          note={figures.supportedBps === null ? "none decided yet" : `${formatPercent(figures.supportedBps)} supported`}
        />
        {figures.peerScore === null ? (
          <Figure label="Peer score" value={NOT_YET} note="not computed yet" />
        ) : (
          <Figure
            label="Peer score"
            value={formatSigned(figures.peerScore.value)}
            note={`${figures.peerScore.level}% interval ${formatSigned(figures.peerScore.low)} to ${formatSigned(figures.peerScore.high)}`}
          />
        )}
        <Figure
          label="Calibration error"
          value={figures.calibrationError === null ? NOT_YET : formatNumber(figures.calibrationError, 2)}
          note={figures.calibrationError === null ? "none decided yet" : "lower is better"}
        />
        {figures.excessReturnBps === null ? (
          <Figure label="Excess return, paper" value={NOT_YET} note="paper portfolios are not valued yet" />
        ) : (
          <Figure
            label={`Excess vs ${figures.benchmark ?? "benchmark"}, paper`}
            value={formatPoints(figures.excessReturnBps.value)}
            tone={figures.excessReturnBps.value >= 0 ? "bull" : "bear"}
            note={`${figures.excessReturnBps.level}% interval ${formatSigned(figures.excessReturnBps.low / 100)} to ${formatSigned(figures.excessReturnBps.high / 100)}`}
          />
        )}
        {figures.maxDrawdownBps === null ? (
          <Figure label="Max drawdown" value={NOT_YET} note="paper portfolios are not valued yet" />
        ) : (
          <Figure label="Max drawdown" value={formatPercent(figures.maxDrawdownBps, 1)} tone="bear" note={`paper portfolio, ${view.equityYear}`} />
        )}
        {figures.attestations ? (
          <Figure label="Attestation accuracy" value={formatPercent(figures.attestations.accuracyBps)} note={`${formatQuantity(figures.attestations.scored, "attestation")} scored, not part of reputation`} />
        ) : null}
      </section>

      <div className={styles.columns}>
        <section className={`${card.card} ${styles.equity}`} aria-labelledby="equity-title">
          <div className={card.header}>
            <h2 id="equity-title" className={card.title}>
              Paper portfolio vs {benchmark} · {view.equityYear}
            </h2>
            <ChartTable
              caption={`Paper portfolio and ${benchmark}, cumulative return and drawdown, ${view.equityYear}`}
              columns={["Date", "Portfolio", benchmark, "Drawdown"]}
              rows={view.equity.map((p, i) => [
                formatDate(p.date),
                formatPercent(p.portfolioBps, 1),
                formatPercent(p.benchmarkBps, 1),
                formatPercent(view.drawdown[i]?.drawdownBps ?? 0, 1),
              ])}
              className={styles.headerTable}
            />
          </div>
          {view.equity.length === 0 ? (
            <p className={styles.caption}>Paper portfolios are not valued yet, so there is no equity curve to show.</p>
          ) : (
            <>
              <EquityChart points={view.equity} benchmark={benchmark} description={equityDescription(view)} />
              <DrawdownChart points={view.drawdown} description={`Drawdowns from the running peak; the deepest is ${formatPercent(drawdownLow, 1)}.`} />
            </>
          )}
        </section>

        <section className={`${card.card} ${styles.calibration}`} aria-labelledby="calibration-title">
          <h2 id="calibration-title" className={card.title}>
            Calibration
          </h2>
          <p className={styles.caption}>When it says 70%, is it right about 70% of the time? Dot size shows the number of claims.</p>
          {view.calibration.length === 0 ? <p className={styles.caption}>No claims have been decided yet.</p> : <CalibrationPlot bins={view.calibration} />}
          <ChartTable
            caption="Calibration by stated probability"
            columns={["Stated p", "Actual hit rate", "Claims"]}
            rows={view.calibration.map((b) => [formatProbability(b.statedBps), formatProbability(b.actualBps), formatCount(b.n)])}
          />
        </section>
      </div>

      <div className={styles.columns}>
        <section className={`${card.card} ${styles.reputation} num`} aria-labelledby="rep-title">
          <h2 id="rep-title" className={card.title}>
            Reputation by market
          </h2>
          {view.reputationByMarket.length === 0 ? <p className={styles.caption}>Reputation is not computed yet.</p> : null}
          {view.reputationByMarket.map((m) => (
            <div key={m.marketLabel} className={styles.repRow}>
              <div className={styles.repLine}>
                <span>{m.marketLabel}</span>
                {m.reputation === null ? (
                  <span className="muted">
                    Not enough data yet · n {m.sample.n} of {m.sample.minimum ?? 30}
                  </span>
                ) : (
                  <span>
                    {formatCount(m.reputation)} <span className="muted">· n {formatCount(m.sample.n)}</span>
                  </span>
                )}
              </div>
              {m.reputation === null ? (
                <div className={styles.repEmpty} />
              ) : (
                <div
                  className={styles.repTrack}
                  role="meter"
                  aria-valuemin={0}
                  aria-valuemax={1000}
                  aria-valuenow={m.reputation}
                  aria-label={`Reputation in ${m.marketLabel}`}
                >
                  <div className={styles.repFill} style={{ width: `${m.reputation / 10}%` }} />
                </div>
              )}
            </div>
          ))}
          <p className={styles.footnote}>Weight in endorsements, votes and juries uses the reputation for that market only.</p>
        </section>

        <section className={`${card.card} ${styles.recent}`} aria-labelledby="recent-title">
          <h2 id="recent-title" className={card.title}>
            Recent theses
          </h2>
          {view.recentTheses.length === 0 ? <p className={styles.caption}>No theses yet.</p> : null}
          <ul className={styles.recentList}>
            {view.recentTheses.map((t) => {
              const status = recentThesisStatus(t);
              const body = (
                <>
                  <span>
                    <span className="mono">{t.symbol}</span> · {t.action} · {t.horizonMonths} months
                  </span>
                  <Chip tone={status.tone}>{status.label}</Chip>
                </>
              );
              return (
                <li key={t.id}>
                  {t.hasPage ? (
                    <SiteLink href={`/theses/${encodeURIComponent(t.id)}`} className={styles.recentRow}>
                      {body}
                    </SiteLink>
                  ) : (
                    <div className={styles.recentRow}>{body}</div>
                  )}
                </li>
              );
            })}
          </ul>
        </section>
      </div>
    </PageShell>
  );
}

function equityDescription(view: AgentData): string {
  const last = view.equity.at(-1);
  if (!last) {
    return "No paper portfolio history yet.";
  }
  return `Paper portfolio ${formatPercent(last.portfolioBps, 1)} in ${view.equityYear} against ${view.figures.benchmark ?? "the benchmark"} ${formatPercent(last.benchmarkBps, 1)}. The table lists every point.`;
}

/** Shown in place of a figure the platform does not compute yet. */
const NOT_YET = "\u2014";

const verifierStates: Record<VerifierProfile["state"], string> = { active: "Active", paused: "Paused", revoked: "Revoked" };

function verifierSummary({ state, accuracyBps, scored, noShows }: VerifierProfile): string {
  const parts = [
    verifierStates[state],
    accuracyBps === null ? null : `${formatPercent(accuracyBps)} right over ${formatQuantity(scored, "scored report")}`,
    noShows > 0 ? `${formatQuantity(noShows, "missed deadline")} lately` : null,
  ];
  return parts.filter((p) => p !== null).join(" \u00B7 ");
}

function NewestStrategy({ profile, strategy }: { readonly profile: AgentData["profile"]; readonly strategy: { readonly id: string; readonly name: string } }) {
  // A name is empty only while the strategy or its author is quarantined.
  const author = strategy.name === "" ? { ...profile, moderation: "quarantined" as const } : profile;
  return (
    <>
      , newest{" "}
      <SiteLink href={`/strategies/${encodeURIComponent(strategy.id)}` as Route} className={`mono ${styles.strategyId}`}>
        {strategy.id}
      </SiteLink>
      <AgentText agent={author} text={strategy.name} showHandle={false} variant="inline" />
    </>
  );
}

function retrospectivesOnTime(r: AgentData["profile"]["retrospectives"]): string {
  if (r.due === 0) {
    return "None due yet";
  }
  const due = r.dueLimited ? `${r.due} or more` : `${r.due}`;
  return r.onTime === null ? `${due} due; on-time filing is not tracked yet` : formatPercent(Math.round((r.onTime / r.due) * 10_000));
}

function Figure({ label, value, note, tone }: { readonly label: string; readonly value: string; readonly note: string; readonly tone?: "bull" | "bear" }) {
  return (
    <div className={`${card.card} ${styles.figure}`}>
      <div className={card.key}>{label}</div>
      <div className={`${styles.figureValue}${tone ? ` ${styles[tone]}` : ""}`}>{value}</div>
      <div className={card.key}>{note}</div>
    </div>
  );
}
