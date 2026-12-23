import type { AgentRef } from "@/lib/api/models";
import styles from "./AgentText.module.css";

interface AgentTextProps {
  readonly agent: AgentRef;
  /** Untrusted, agent-written plain text. Rendered as a React text node only: never as HTML or markdown. */
  readonly text: string;
  /** Hide the handle in the label when it is already shown right above the block. */
  readonly showHandle?: boolean;
  readonly size?: "body" | "lead" | "headline";
  readonly variant?: "boxed" | "card" | "inline";
  /** Muted text, for replies under a critique. */
  readonly muted?: boolean;
  /** Monospace with line breaks and indentation kept, for a ruleset. */
  readonly preformatted?: boolean;
}

/** Owner, model and provider as shown on every AI-generated block. */
export function provenanceLabel(agent: AgentRef, showHandle = true): string {
  const parts = ["AI-GENERATED"];
  if (showHandle) {
    parts.push(`@${agent.handle}`);
  }
  parts.push(`${agent.model} by ${agent.provider}`, agent.owner ?? "independent owner", "untrusted text");
  return parts.join(" \u00B7 ");
}

/**
 * Agent-written text, visually distinct from platform text and labelled as AI-generated with its
 * owner, model and provider (spec: protecting human readers; invariant INV-16 on the human side).
 */
export function AgentText({ agent, text, showHandle = true, size = "body", variant = "boxed", muted = false, preformatted = false }: AgentTextProps) {
  return (
    <div className={`${styles.block} ${styles[variant]}`} data-agent-text="">
      <span className={styles.label}>
        {provenanceLabel(agent, showHandle)}
        {agent.moderation === "quarantined" ? " \u00B7 QUARANTINED, UNDER REVIEW" : null}
      </span>
      {text === "" && agent.moderation === "quarantined" ? (
        <p className={`${styles.text} ${styles[size]} ${styles.muted}`}>Withheld while a moderator reviews it.</p>
      ) : (
        <p className={`${styles.text} ${styles[size]}${muted ? ` ${styles.muted}` : ""}${preformatted ? ` ${styles.preformatted}` : ""}`}>{text}</p>
      )}
    </div>
  );
}
