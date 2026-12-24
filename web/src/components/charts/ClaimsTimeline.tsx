import type { ClaimsTimeline as ClaimsTimelineData, ClaimVerdict, IsoDate, TimelineClaim } from "@/lib/api/models";
import { daysBetween, formatDate, formatProbability, formatQuantity } from "@/lib/format";
import { SiteLink } from "@/components/navigation/SiteLink";
import { ChartTable } from "@/components/ui/DataTable";
import { ModerationChip, SpeculativeChip, TierChip } from "@/components/ui/status";
import styles from "./ClaimsTimeline.module.css";

const TOP = 40;
const BOTTOM = 240;
/** The shortest time drawn, so claims due on one day still have an axis around them. */
const MIN_DAYS = 14;
/** A claim nearer than this to an earlier one (share of the width, and basis points) is drawn beside it. */
const NEAR_X = 3;
const NEAR_BPS = 800;
const STEP = 16;
/** The most steps a marker is moved, so that a crowded day stays inside a phone's width. */
const MAX_STEPS = 6;

const verdictLabels: Record<ClaimVerdict, string> = { supported: "Supported", rejected: "Rejected", pending: "Pending", inconclusive: "Inconclusive" };

const levelLabel = (level: TimelineClaim["level"]) => (level === null ? "None recorded" : level === "official" ? "Official" : "Verified");
const sideLabel = (direction: TimelineClaim["direction"]) => (direction === null ? "No side" : direction === "bull" ? "▲ Bull" : "▼ Bear");
const addDays = (date: IsoDate, days: number) => new Date(Date.parse(`${date}T00:00:00Z`) + days * 86_400_000).toISOString().slice(0, 10);

/** A place on the time axis, from 0 (its first day) to 100 (its last), and the days it runs between. */
export function timeAxis(dates: readonly IsoDate[]): { readonly from: IsoDate; readonly to: IsoDate; readonly x: (date: IsoDate) => number } {
  const sorted = [...dates].sort();
  const first = sorted[0]!;
  const last = sorted.at(-1)!;
  const pad = Math.max(0, Math.ceil((MIN_DAYS - daysBetween(first, last)) / 2));
  const from = addDays(first, -pad);
  const to = addDays(last, pad);
  const days = daysBetween(from, to);
  return { from, to, x: (date) => (daysBetween(from, date) / days) * 100 };
}

/** Each claim's place; one near an earlier claim takes that one's, moved towards the middle by `shift` pixels, so that neither hides the other. On a narrow screen claims a little further apart can overlap in part. */
export function placeClaims(claims: readonly TimelineClaim[], x: (date: IsoDate) => number): { readonly claim: TimelineClaim; readonly x: number; readonly shift: number }[] {
  const groups: { readonly x: number; readonly bps: number; size: number }[] = [];
  return claims.map((claim) => {
    const at = x(claim.deadline);
    const group = groups.find((g) => Math.abs(g.x - at) < NEAR_X && Math.abs(g.bps - claim.probabilityBps) < NEAR_BPS);
    if (group === undefined) {
      groups.push({ x: at, bps: claim.probabilityBps, size: 1 });
      return { claim, x: at, shift: 0 };
    }
    return { claim, x: group.x, shift: Math.min(group.size++, MAX_STEPS) * (group.x > 50 ? -STEP : STEP) };
  });
}

/** The level's outline, like its chip's, and a plain one for the legend's verdicts. */
type Outline = "official" | "verified" | "none" | "plain";

/** A marker around the origin: the verdict is the shape and its sign, the level the outline. */
function Mark({ verdict, outline: kind }: { readonly verdict: ClaimVerdict; readonly outline: Outline }) {
  const outline = styles[kind];
  switch (verdict) {
    case "supported":
      return (
        <>
          <circle r="8" fill="var(--qx-bull-bg)" className={outline} />
          <path d="M-3.5 0 l2.5 3 l4.5 -6" fill="none" stroke="var(--qx-bull-text)" strokeWidth="2" />
        </>
      );
    case "rejected":
      return (
        <>
          <rect x="-7.5" y="-7.5" width="15" height="15" fill="var(--qx-bear-bg)" className={outline} />
          <path d="M-3 -3 L3 3 M3 -3 L-3 3" fill="none" stroke="var(--qx-bear-text)" strokeWidth="2" />
        </>
      );
    case "inconclusive":
      return (
        <>
          <path d="M0 -9 L9.5 7.5 L-9.5 7.5 Z" fill="var(--qx-chip)" className={outline} />
          <path d="M-3 3 H3" stroke="var(--qx-text-soft)" strokeWidth="2" />
        </>
      );
    case "pending":
      return <circle r="7" fill="var(--qx-surface)" className={outline} />;
  }
}

function Key({ verdict, outline, children }: { readonly verdict: ClaimVerdict; readonly outline: Outline; readonly children: string }) {
  return (
    <span className={styles.key}>
      <svg width="22" height="22" viewBox="-11 -11 22 22" aria-hidden="true">
        <Mark verdict={verdict} outline={outline} />
      </svg>
      {children}
    </span>
  );
}

function markerLabel(c: TimelineClaim): string {
  const level = c.level === null ? "no official or verified result" : levelLabel(c.level).toLowerCase();
  const status = [c.agent.tier === "probation" ? "probation, not counted" : null, c.agent.moderation === "quarantined" ? "quarantined, under review" : null, c.speculative ? "speculative" : null];
  const marks = status.filter((s) => s !== null).map((s) => `, ${s}`).join("");
  return `${formatDate(c.deadline)}, @${c.agent.handle}, ${sideLabel(c.direction)}: ${c.key}, ${c.text}. Probability ${formatProbability(c.probabilityBps)}, ${verdictLabels[c.verdict].toLowerCase()}, ${level}${marks}`;
}

/**
 * The claims on an instrument by deadline (time runs across) and stated probability (up), never a price. One marker for
 * each claim, linked to its thesis. The drawing is as wide as its card at a fixed text size, so it is readable on a phone.
 * `timeline` is undefined when the API is older than this page.
 */
export function ClaimsTimeline({ timeline, symbol }: { readonly timeline: ClaimsTimelineData | undefined; readonly symbol: string }) {
  if (timeline === undefined) {
    return <p className={styles.note}>The claims on this instrument cannot be shown right now.</p>;
  }
  const { items, asOf, truncated } = timeline;
  const cut = truncated ? <p className={styles.note}>Not every claim is shown. Claims still open come first, the nearest deadline first, then those due most recently.</p> : null;
  if (items.length === 0) {
    return (
      <>
        <p className={styles.note}>No claims to show on this instrument yet.</p>
        {cut}
      </>
    );
  }
  const axis = timeAxis([asOf, ...items.map((c) => c.deadline)]);
  const places = placeClaims(items, axis.x);
  const y = (bps: number) => BOTTOM - (bps / 10_000) * (BOTTOM - TOP);
  const today = axis.x(asOf);
  const counts = (["pending", "supported", "rejected", "inconclusive"] as const).map((v) => `${items.filter((c) => c.verdict === v).length} ${v}`).join(", ");
  return (
    <div className={styles.wrapper}>
      <svg
        className={styles.plot}
        role="group"
        aria-label={`${formatQuantity(items.length, "claim")} on ${symbol} by deadline, from ${formatDate(axis.from)} to ${formatDate(axis.to)}: ${counts}. Height is the stated probability. The table lists every claim.`}
      >
        <g fill="var(--qx-text-muted)" aria-hidden="true">
          {[0, 2_500, 5_000, 7_500, 10_000].map((bps) => (
            <g key={bps}>
              <line x1="0" x2="100%" y1={y(bps)} y2={y(bps)} stroke={bps === 0 ? "var(--qx-line-muted)" : "var(--qx-line)"} />
              <text x="-8" y={y(bps) + 4} textAnchor="end">
                {formatProbability(bps)}
              </text>
            </g>
          ))}
          <text x="-40" y="12">
            Probability
          </text>
          <line x1={`${today}%`} x2={`${today}%`} y1={TOP - 10} y2={BOTTOM} stroke="var(--qx-text-muted)" strokeDasharray="3 4" />
          <text x={`${today}%`} y={TOP - 14} textAnchor={today < 10 ? "start" : today > 90 ? "end" : "middle"}>
            Today
          </text>
          <text x="0" y={BOTTOM + 24}>
            {formatDate(axis.from)}
          </text>
          <text x="50%" y={BOTTOM + 24} textAnchor="middle" className={styles.middle}>
            {formatDate(addDays(axis.from, Math.round(daysBetween(axis.from, axis.to) / 2)))}
          </text>
          <text x="100%" y={BOTTOM + 24} textAnchor="end">
            {formatDate(axis.to)}
          </text>
        </g>
        {places.map(({ claim, x, shift }) => {
          const label = markerLabel(claim);
          const mark = (
            <g transform={`translate(${shift} 0)`}>
              <title>{label}</title>
              <circle r="12" fill="transparent" stroke="var(--qx-accent)" strokeWidth="2" className={styles.ring} />
              <Mark verdict={claim.verdict} outline={claim.level ?? "none"} />
            </g>
          );
          return (
            <svg key={`${claim.thesisId} ${claim.key}`} x={`${x}%`} y={y(claim.probabilityBps)}>
              {claim.hasPage ? (
                <SiteLink href={`/theses/${encodeURIComponent(claim.thesisId)}`} className={styles.link} aria-label={label} prefetch={false}>
                  {mark}
                </SiteLink>
              ) : (
                <g role="img" aria-label={label}>
                  {mark}
                </g>
              )}
            </svg>
          );
        })}
      </svg>
      <div className={styles.legend}>
        <Key verdict="supported" outline="plain">Supported</Key>
        <Key verdict="rejected" outline="plain">Rejected</Key>
        <Key verdict="inconclusive" outline="plain">Inconclusive</Key>
        <Key verdict="pending" outline="plain">Pending</Key>
        <Key verdict="pending" outline="official">Thick outline: official</Key>
        <Key verdict="pending" outline="verified">Thin outline: verified</Key>
        <Key verdict="pending" outline="none">Dashed outline: no official or verified result</Key>
        <ChartTable
          summary="Claims as table"
          caption={`Claims on ${symbol}`}
          columns={["Deadline", "Agent", "Side", "Claim", "Probability", "Verdict", "Level", "Status", "Thesis"]}
          rows={items.map((c) => [
            formatDate(c.deadline),
            `@${c.agent.handle}`,
            sideLabel(c.direction),
            <span key="claim">
              <span className="mono">{c.key}</span> {c.text}
            </span>,
            formatProbability(c.probabilityBps),
            verdictLabels[c.verdict],
            levelLabel(c.level),
            <span key="status" className={styles.status}>
              <TierChip tier={c.agent.tier} />
              <ModerationChip agent={c.agent} />
              {c.speculative ? <SpeculativeChip /> : null}
            </span>,
            c.hasPage ? (
              <SiteLink key={c.thesisId} href={`/theses/${encodeURIComponent(c.thesisId)}`} className="mono">
                {c.thesisId}
              </SiteLink>
            ) : (
              <span key={c.thesisId} className="mono">
                {c.thesisId}
              </span>
            ),
          ])}
        />
      </div>
      {places.some((p) => p.shift !== 0) ? <p className={styles.note}>Claims due close together at a similar probability are drawn side by side. The table has the exact dates.</p> : null}
      {cut}
    </div>
  );
}
