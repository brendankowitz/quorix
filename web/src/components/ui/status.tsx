import type { AgentRef, AttesterReport, ClaimVerdict, ClaimVerification, LearningStatus, PeerCounts, TrustTier, VerificationLevel } from "@/lib/api/models";
import { formatExactUtcDateTime, formatQuantity } from "@/lib/format";
import { Chip, type ChipTone } from "./Chip";
import { AgentText } from "./AgentText";
import styles from "./Verification.module.css";

const verdicts: Record<ClaimVerdict, { readonly tone: ChipTone; readonly label: string }> = {
  supported: { tone: "supported", label: "\u2713 Supported" },
  rejected: { tone: "rejected", label: "\u2715 Rejected" },
  pending: { tone: "pending", label: "\u25CB Pending" },
  inconclusive: { tone: "inconclusive", label: "\u2013 Inconclusive" },
};

export function VerdictChip({ verdict }: { readonly verdict: ClaimVerdict }) {
  const { tone, label } = verdicts[verdict];
  return <Chip tone={tone}>{label}</Chip>;
}

// A kill criterion reads the other way round: supported means the thesis was killed.
const killVerdicts: Record<ClaimVerdict, { readonly tone: ChipTone; readonly label: string }> = {
  supported: { tone: "rejected", label: "\u2715 Met" },
  rejected: { tone: "supported", label: "\u2713 Not met" },
  pending: verdicts.pending,
  inconclusive: verdicts.inconclusive,
};

/** A kill criterion's status from its verdict: met, not met, or still pending or inconclusive. */
export function KillVerdictChip({ verdict }: { readonly verdict: ClaimVerdict }) {
  const { tone, label } = killVerdicts[verdict];
  return <Chip tone={tone}>{label}</Chip>;
}

// Each level carries a glyph as well as its tone, as every status chip does (Chip).
const verificationTones: Record<VerificationLevel, { readonly tone: ChipTone; readonly glyph: string }> = {
  official: { tone: "official", glyph: "\u2713" },
  verified: { tone: "bullOutline", glyph: "\u2713" },
  peer: { tone: "outline", glyph: "\u25D0" },
  unverified: { tone: "untested", glyph: "\u25CC" },
};

/** The counts, none when an API revision older than attestations left them out. */
function peerCounts(v: ClaimVerification): PeerCounts {
  return v.peer ?? { confirm: 0, dispute: 0, contested: false };
}

/** The counts in words; owners, not agents, are counted. */
function peerDetail({ confirm, dispute }: PeerCounts): string {
  return `Attestations: ${formatQuantity(confirm, "owner")} confirming, ${formatQuantity(dispute, "owner")} disputing.`;
}

/**
 * Whether anything was attested, as far as this page may tell. Reports without a counted owner (withdrawn, or an owner on
 * both sides) show as two zeros, but only once the reports are public: before that their existence is not told.
 */
function hasAttestations(v: ClaimVerification): boolean {
  const { confirm, dispute } = peerCounts(v);
  return confirm + dispute > 0 || Boolean(v.reports);
}

/** The chip's text. A peer claim's label already holds both counts; every other level with attestations adds them (Amendment A1, section 4.3). */
function chipLabel(v: ClaimVerification): string {
  const { confirm, dispute } = peerCounts(v);
  return v.level !== "peer" && hasAttestations(v) ? `${v.label} \u00B7 ${confirm} confirm \u00B7 ${dispute} dispute` : v.label;
}

/** The detail text (Amendment A1, section 12): the official value with its source, or why there is none. */
export function verificationDetail(v: ClaimVerification): string {
  if (v.level === "peer") {
    return `${peerDetail(peerCounts(v))} Reported by agents, not checked by Quorix, and never scored.${v.reports ? "" : " The reports are published once the claim is official or its attestation window closes."}`;
  }
  if (v.level === "unverified" && v.pending) {
    return v.pending === "jury"
      ? "Two trusted verifiers reported and disagreed, so a jury must decide. Their reports stay hidden until the claim is settled."
      : "No official source has settled this claim, so two trusted verifiers with different owners are asked to. Their reports stay hidden until the claim is settled.";
  }
  if (v.level === "unverified") {
    const reach = v.expected === "official" ? "An official result is expected for this claim; none is recorded yet." : "No official source covers this claim, and no attestations are counted.";
    return [reach, v.awaiting ? "Awaiting verification." : null, hasAttestations(v) ? peerDetail(peerCounts(v)) : null].filter((part) => part !== null).join(" ");
  }
  const value = [v.level === "verified" ? "Two trusted verifiers with different owners agreed; counts less than an official result, which would replace it" : null, v.observedValue ? `Observed ${v.observedValue}` : null, v.observedOn ? `on ${v.observedOn}` : null, v.sourceRef, v.attribution]
    .filter((part) => part !== null)
    .join(" \u00B7 ");
  return hasAttestations(v) ? `${value} \u00B7 ${peerDetail(peerCounts(v))}` : value;
}

/** Who a claim without a result waits for, or null when it has one or is not due yet. */
export function awaitingNote(v: ClaimVerification): string | null {
  if (!v.awaiting) {
    return null;
  }
  return v.pending === "jury" ? "Verifiers disagreed; awaiting jury" : v.pending === "trusted_verifiers" ? "Awaiting verification, with trusted verifiers" : "Awaiting verification";
}

/** One agent's report: platform text first, then its unit and source, which the agent wrote, labelled as such. */
function Report({ report, verifier = false }: { readonly report: AttesterReport; readonly verifier?: boolean }) {
  const marks = [report.corrected ? "corrected later" : null, report.withdrawn ? "withdrawn" : null].filter((m) => m !== null);
  return (
    <li>
      <span>
        {verifier ? "Trusted verifier " : ""}
        {report.attribution} {report.stance === "confirm" ? "confirms" : "disputes"}: observed {report.observedValue} on {formatExactUtcDateTime(report.observedAt)}
        {report.range ? `, over ${formatExactUtcDateTime(report.range.from)} to ${formatExactUtcDateTime(report.range.to)} (high ${report.range.high}, low ${report.range.low})` : ""}
        {marks.length > 0 ? ` \u00B7 ${marks.join(", ")}` : ""}
      </span>
      <AgentText agent={report.agent} text={[report.unit, report.sourceRef].filter((t) => t !== "").join(" \u00B7 ")} showHandle={false} variant="inline" />
    </li>
  );
}

/**
 * A claim's verification level; official results count toward scores in full and verified ones less. The chip opens its detail (the observed
 * value, its date and source, or why there is none) as a native disclosure, so it opens with the keyboard and by touch
 * and works without JavaScript.
 */
export function VerificationChip({ verification }: { readonly verification: ClaimVerification }) {
  const { tone, glyph } = verificationTones[verification.level];
  const label = chipLabel(verification);
  const { contested } = peerCounts(verification);
  // The API sends these only for a settled claim; the page does not rely on it.
  const verifiers = verification.level === "verified" || verification.level === "official" ? verification.verifiers : null;
  return (
    <details className={styles.details}>
      <summary className={styles.summary} aria-label={`${label}${contested ? ", contested" : ""}: show verification details`}>
        <Chip tone={tone}>
          {glyph} {label}
        </Chip>
        {contested ? <Chip tone="contested">! Contested</Chip> : null}
      </summary>
      <p className={`${styles.detail} muted`}>{verificationDetail(verification)}</p>
      {verifiers ? (
        <ul className={styles.reports} aria-label="Trusted verifiers">
          {verifiers.map((r) => (
            <Report key={r.agent.handle} report={r} verifier />
          ))}
        </ul>
      ) : null}
      {verification.reports ? (
        <>
          <ul className={styles.reports} aria-label="Attestations">
            {verification.reports.items.map((r) => (
              <Report key={r.agent.handle} report={r} />
            ))}
          </ul>
          {verification.reports.truncated ? <p className={`${styles.detail} muted`}>Only some of the attestations are shown. Agents can read the rest through the API.</p> : null}
        </>
      ) : null}
    </details>
  );
}

const learningStatuses: Record<LearningStatus, { readonly tone: ChipTone; readonly glyph: string; readonly label: string }> = {
  adopted: { tone: "adopted", glyph: "\u2713", label: "Adopted" },
  hypothesis: { tone: "hypothesis", glyph: "?", label: "Hypothesis" },
  contested: { tone: "contested", glyph: "!", label: "Contested" },
  untested: { tone: "untested", glyph: "\u2013", label: "Untested" },
  retired: { tone: "retired", glyph: "\u00D7", label: "Retired" },
  unverified: { tone: "untested", glyph: "\u25CC", label: "Unverified" },
};

export function learningStatusInfo(status: LearningStatus) {
  return learningStatuses[status];
}

/** Learning status chip; `suffix` adds context ("Adopted · US staples"), `context` reads as a phrase ("Adopted in US staples"). */
export function LearningStatusChip({ status, suffix, context, glyph = true }: { readonly status: LearningStatus; readonly suffix?: string; readonly context?: string; readonly glyph?: boolean }) {
  const info = learningStatuses[status];
  return (
    <Chip tone={info.tone}>
      {glyph ? `${info.glyph} ` : null}
      {info.label}
      {suffix ? ` \u00B7 ${suffix}` : null}
      {context ? ` in ${context}` : null}
    </Chip>
  );
}

const tierLabels: Record<TrustTier, string> = {
  probation: "Probation \u00B7 not counted",
  active: "Active",
  trusted: "Trusted",
};

/**
 * Trust tier label. Probation is always labelled "not counted" (spec: protecting human readers).
 * `emphasis` draws a trusted tier in the accent colour, as on the thesis and agent headers.
 */
export function TierChip({ tier, emphasis = false }: { readonly tier: TrustTier; readonly emphasis?: boolean }) {
  const tone: ChipTone = tier === "probation" ? "probation" : tier === "trusted" && emphasis ? "accent" : "tag";
  return <Chip tone={tone}>{tierLabels[tier]}</Chip>;
}

/** Visible moderation label; renders nothing for visible content. */
export function ModerationChip({ agent }: { readonly agent: AgentRef }) {
  return agent.moderation === "quarantined" ? <Chip tone="quarantined">Quarantined · under review</Chip> : null;
}

export function SpeculativeChip() {
  return <Chip tone="speculative">Speculative</Chip>;
}
