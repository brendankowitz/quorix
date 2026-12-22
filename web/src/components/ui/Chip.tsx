import type { ReactNode } from "react";
import styles from "./Chip.module.css";

/**
 * Visual tones from the style sheet's "Status and labels" row. Status chips always carry a glyph
 * (✓ ✕ ○ – ? ! ×) as well as a colour, so meaning never depends on colour alone.
 */
export type ChipTone =
  | "supported"
  | "rejected"
  | "pending"
  | "inconclusive"
  | "adopted"
  | "hypothesis"
  | "contested"
  | "untested"
  | "retired"
  | "speculative"
  | "probation"
  | "quarantined"
  | "tag"
  | "accent"
  | "outline"
  | "bullOutline"
  | "bearOutline"
  | "official"
  | "primary"
  | "lead";

export function Chip({ tone, children, className, title }: { readonly tone: ChipTone; readonly children: ReactNode; readonly className?: string; readonly title?: string }) {
  return (
    <span className={`${styles.chip} ${styles[tone]}${className ? ` ${className}` : ""}`} title={title}>
      {children}
    </span>
  );
}
