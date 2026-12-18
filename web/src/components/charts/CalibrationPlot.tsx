import type { CalibrationBin } from "@/lib/api/models";
import { formatProbability } from "@/lib/format";

/**
 * Calibration plot: stated probability (x) against the share of claims supported (y), one dot per
 * bin sized by the number of claims. Points on the dashed diagonal are perfectly calibrated.
 */
export function CalibrationPlot({ bins }: { readonly bins: readonly CalibrationBin[] }) {
  const x = (bps: number) => 40 + (bps / 10_000) * 240;
  const y = (bps: number) => 280 - (bps / 10_000) * 240;
  const worstGap = bins.reduce((m, b) => Math.max(m, Math.abs(b.actualBps - b.statedBps)), 0);
  const label = `Calibration plot of ${bins.length} probability bins. The largest gap between stated probability and actual hit rate is ${formatProbability(worstGap)}. The table lists every bin.`;
  return (
    <svg viewBox="0 0 300 300" role="img" aria-label={label} style={{ width: "100%", maxWidth: 340, height: "auto", display: "block", alignSelf: "center" }}>
      <rect x="40" y="40" width="240" height="240" fill="none" stroke="var(--qx-line-strong)" />
      <line x1="40" y1="280" x2="280" y2="40" stroke="var(--qx-line-faint)" strokeDasharray="4 4" />
      <g fill="var(--qx-accent)" fillOpacity="0.85">
        {bins.map((b) => (
          <circle key={b.statedBps} cx={x(b.statedBps)} cy={y(b.actualBps)} r={Math.max(2, 0.9 * Math.sqrt(b.n))} />
        ))}
      </g>
      <g fill="var(--qx-text-muted)" fontSize="11" fontFamily="var(--qx-font-mono)">
        <text x="36" y="296">0</text>
        <text x="270" y="296">1.0</text>
        <text x="20" y="284">0</text>
        <text x="12" y="44">1.0</text>
      </g>
      <text x="104" y="28" fill="var(--qx-text-soft)" fontSize="12" fontFamily="var(--qx-font-body)">
        Actual hit rate ↑ · stated p →
      </text>
    </svg>
  );
}
