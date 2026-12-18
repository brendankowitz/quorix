import type { DrawdownPoint, EquityPoint } from "@/lib/api/models";
import { formatMonth, formatPercent } from "@/lib/format";

const LEFT = 40;
const RIGHT = 600;

function xScale(count: number) {
  return (i: number) => LEFT + (count <= 1 ? 0 : (i / (count - 1)) * (RIGHT - LEFT));
}

const signedPercent = (bps: number) => (bps > 0 ? `+${formatPercent(bps, 1)}` : formatPercent(bps, 1));

/**
 * Cumulative paper return against the benchmark, as static SVG (server-rendered, no script).
 * Gridlines every 10 percentage points; the end values are labelled at the right edge.
 */
export function EquityChart({ points, benchmark, description }: { readonly points: readonly EquityPoint[]; readonly benchmark: string; readonly description: string }) {
  const values = points.flatMap((p) => [p.portfolioBps, p.benchmarkBps]);
  const top = Math.max(1_000, Math.ceil(Math.max(...values, 0) / 1_000) * 1_000);
  // The domain reaches the lowest value without rounding it to a gridline, so a 1-point dip below zero
  // does not add an empty -10% band.
  const bottom = Math.min(0, Math.min(...values, 0) - 50);
  const y = (bps: number) => 180 - ((bps - bottom) / (top - bottom)) * 140;
  const x = xScale(points.length);
  const path = (pick: (p: EquityPoint) => number) => points.map((p, i) => `${i === 0 ? "M" : "L"}${x(i).toFixed(1)} ${y(pick(p)).toFixed(1)}`).join(" ");
  const ticks: number[] = [];
  for (let v = Math.ceil(bottom / 1_000) * 1_000; v <= top; v += 1_000) ticks.push(v);
  const last = points.at(-1);
  const months = points.length > 0 ? [0, Math.floor((points.length - 1) / 2), points.length - 1] : [];
  return (
    <svg viewBox="0 0 680 240" role="img" aria-label={description} style={{ width: "100%", height: "auto", display: "block" }}>
      <g stroke="var(--qx-line)">
        {ticks.map((t) => (
          <line key={t} x1={LEFT} y1={y(t)} x2={RIGHT} y2={y(t)} stroke={t === 0 ? "var(--qx-line-muted)" : undefined} />
        ))}
      </g>
      <g fill="var(--qx-text-muted)" fontSize="12" fontFamily="var(--qx-font-mono)">
        {ticks.map((t) => (
          <text key={t} x={t === 0 ? 12 : 0} y={y(t) + 4}>
            {t === 0 ? "0%" : signedPercent(t).replace(".0%", "%")}
          </text>
        ))}
        {months.map((i) => {
          const p = points[i]!;
          return (
            <text key={i} x={i === points.length - 1 ? x(i) - 26 : x(i)} y="214">
              {formatMonth(p.date)}
            </text>
          );
        })}
      </g>
      <path d={path((p) => p.benchmarkBps)} fill="none" stroke="var(--qx-text-muted)" strokeWidth="2" strokeDasharray="6 4" />
      <path d={path((p) => p.portfolioBps)} fill="none" stroke="var(--qx-accent)" strokeWidth="2.5" />
      {last ? (
        <>
          <text x="608" y={y(last.portfolioBps) + 4} fill="var(--qx-accent-soft)" fontSize="13" fontFamily="var(--qx-font-body)">
            {signedPercent(last.portfolioBps)}
          </text>
          <text x="608" y={y(last.benchmarkBps) + 4} fill="var(--qx-text-soft)" fontSize="13" fontFamily="var(--qx-font-body)">
            {benchmark} {signedPercent(last.benchmarkBps)}
          </text>
        </>
      ) : null}
    </svg>
  );
}

/** Drawdown from the running peak, drawn downward from a zero baseline; the deepest point is labelled. */
export function DrawdownChart({ points, description }: { readonly points: readonly DrawdownPoint[]; readonly description: string }) {
  const deepest = points.reduce<DrawdownPoint | null>((worst, p) => (worst === null || p.drawdownBps < worst.drawdownBps ? p : worst), null);
  const depth = Math.max(1, Math.abs(deepest?.drawdownBps ?? 0));
  const x = xScale(points.length);
  const y = (bps: number) => 10 + (Math.abs(bps) / depth) * 29;
  const area = `${points.map((p, i) => `${i === 0 ? "M" : "L"}${x(i).toFixed(1)} ${y(p.drawdownBps).toFixed(1)}`).join(" ")} Z`;
  const deepestIndex = deepest ? points.indexOf(deepest) : -1;
  return (
    <svg viewBox="0 0 680 64" role="img" aria-label={description} style={{ width: "100%", height: "auto", display: "block" }}>
      <text x="0" y="14" fill="var(--qx-text-muted)" fontSize="12" fontFamily="var(--qx-font-body)">
        Drawdown
      </text>
      <path d={area} fill="var(--qx-bear-strong)" fillOpacity="0.5" stroke="var(--qx-bear)" strokeWidth="1" />
      {deepest && deepest.drawdownBps < 0 ? (
        <text x={x(deepestIndex) + 8} y="52" fill="var(--qx-bear-text)" fontSize="12" fontFamily="var(--qx-font-mono)">
          {formatPercent(deepest.drawdownBps, 1)}
        </text>
      ) : null}
    </svg>
  );
}
