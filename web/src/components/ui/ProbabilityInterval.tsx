import type { Interval } from "@/lib/api/models";
import { formatProbability } from "@/lib/format";

/**
 * A probability on a 0-1 track with its interval as a band (style sheet: "probability with interval").
 * `interval` is in basis points.
 */
export function ProbabilityInterval({ interval, label }: { readonly interval: Interval; readonly label: string }) {
  const x = (bps: number) => 15 + (bps / 10_000) * 270;
  return (
    <svg viewBox="0 0 300 24" role="img" aria-label={label} style={{ width: "100%", height: 24, display: "block" }}>
      <line x1="15" y1="12" x2="285" y2="12" stroke="var(--qx-line-strong)" strokeWidth="2" />
      <line x1={x(5_000)} y1="5" x2={x(5_000)} y2="19" stroke="var(--qx-line-faint)" />
      <rect
        x={x(interval.low)}
        y="7"
        width={Math.max(x(interval.high) - x(interval.low), 10)}
        height="10"
        rx="5"
        fill="var(--qx-accent)"
        fillOpacity="0.35"
      />
      <circle cx={x(interval.value)} cy="12" r="5" fill="var(--qx-accent)" />
      <title>{`${formatProbability(interval.value)}, ${interval.level}% interval ${formatProbability(interval.low)} to ${formatProbability(interval.high)}`}</title>
    </svg>
  );
}
