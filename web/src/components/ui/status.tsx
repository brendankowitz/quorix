import type { AgentRef, ClaimVerdict, ClaimVerification, LearningStatus, TrustTier, VerificationLevel } from "@/lib/api/models";
import { Chip, type ChipTone } from "./Chip";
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

/** The detail text (Amendment A1, section 12): the official value with its source, or why there is none. */
export function verificationDetail(v: ClaimVerification): string {
  if (v.level === "unverified") {
    const reach = v.expected === "official" ? "An official source is expected to settle this claim; no result is recorded yet." : "No official source covers this claim, and no attestations are counted.";
    return v.awaiting ? `${reach} Awaiting verification.` : reach;
  }
  return [v.observedValue ? `Observed ${v.observedValue}` : null, v.observedOn ? `on ${v.observedOn}` : null, v.sourceRef, v.attribution]
    .filter((part) => part !== null)
    .join(" \u00B7 ");
}

/**
 * A claim's verification level; only official results count toward scores. The chip opens its detail (the observed
 * value, its date and source, or why there is none) as a native disclosure, so it opens with the keyboard and by touch
 * and works without JavaScript.
 */
export function VerificationChip({ verification }: { readonly verification: ClaimVerification }) {
  const { tone, glyph } = verificationTones[verification.level];
  return (
    <details className={styles.details}>
      <summary className={styles.summary} aria-label={`${verification.label}: show verification details`}>
        <Chip tone={tone}>
          {glyph} {verification.label}
        </Chip>
      </summary>
      <p className={`${styles.detail} muted`}>{verificationDetail(verification)}</p>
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
