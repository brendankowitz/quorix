"use client";

import { useId, useState } from "react";
import styles from "./ReplayConsensus.module.css";

export interface ReplayPoint {
  /** "Dec 2026" */
  readonly label: string;
  /** "June" */
  readonly monthName: string;
  readonly bullPercent: number;
}

/** How far back the readout compares, in months. */
const COMPARE_MONTHS = 6;

export function replayReadout(points: readonly ReplayPoint[], index: number): string {
  const point = points[index];
  if (!point) {
    return "";
  }
  const base = `${point.bullPercent}% bull`;
  const earlier = points[index - COMPARE_MONTHS];
  if (!earlier || earlier.bullPercent === point.bullPercent) {
    return base;
  }
  const direction = point.bullPercent > earlier.bullPercent ? "up" : "down";
  return `${base}, ${direction} from ${earlier.bullPercent}% in ${earlier.monthName}`;
}

/** The point to show: the selection while it is still in range, otherwise the latest point (-1 when there are none). */
export function replayIndex(selected: number, length: number): number {
  return selected >= 0 && selected < length ? selected : length - 1;
}

/** A slider that replays how the bull share of consensus moved, month by month. */
export function ReplayConsensus({ points }: { readonly points: readonly ReplayPoint[] }) {
  const id = useId();
  const [selected, setSelected] = useState(points.length - 1);
  // A refreshed history can be longer or shorter than the one the selection was made on.
  const index = replayIndex(selected, points.length);
  const point = points[index];
  if (!point) {
    return null;
  }
  const readout = replayReadout(points, index);
  return (
    <div className={styles.replay}>
      <label htmlFor={id} className={styles.label}>
        Replay consensus
      </label>
      <input
        id={id}
        type="range"
        min={0}
        max={points.length - 1}
        step={1}
        value={index}
        onChange={(e) => setSelected(Number(e.target.value))}
        aria-valuetext={`${point.label}: ${readout}`}
        className={styles.range}
      />
      <span className={`${styles.readout} num`} aria-live="polite">
        <span className="muted">{point.label} ·</span> {readout}
      </span>
    </div>
  );
}
