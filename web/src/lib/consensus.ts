import type { Bps, MarketMapTile } from "@/lib/api/models";
import { formatCount, formatPercent } from "./format";

export type ConsensusBucket = "strongBear" | "bear" | "mixed" | "bull" | "strongBull";

/**
 * Market-map colour buckets (design legend): strong bear under 35% bull, mixed 45-55%, strong bull
 * over 65%. Boundaries are inclusive of the mixed band.
 */
export function consensusBucket(bullBps: Bps): ConsensusBucket {
  if (bullBps < 3_500) return "strongBear";
  if (bullBps < 4_500) return "bear";
  if (bullBps <= 5_500) return "mixed";
  if (bullBps <= 6_500) return "bull";
  return "strongBull";
}

/** Glyph that travels with the colour, so the bucket never depends on colour alone. */
export function bucketGlyph(bucket: ConsensusBucket): string {
  switch (bucket) {
    case "strongBear":
    case "bear":
      return "\u25BC";
    case "mixed":
      return "\u25C6";
    case "bull":
    case "strongBull":
      return "\u25B2";
  }
}

export type TileLabelLength = "full" | "short" | "minimal";

/**
 * `▲ 68% bull · n 212` (full), `▲ 68% · n 212` (short), `▲ 68%` (minimal), where n is the counted sample.
 * Mixed consensus never says "bull": `◆ 51% · n 64`. With nothing counted there is no share to show:
 * `– no counted theses`, or `– consensus withheld` when the read listed too many theses to check the
 * opposing-theses rule. Narrow tiles use the shorter forms so nothing is cut mid-number.
 */
export function tileLabel(tile: Pick<MarketMapTile, "bullBps" | "counted" | "consensusWithheld">, length: TileLabelLength = "full"): string {
  if (tile.consensusWithheld) {
    return length === "minimal" ? "\u2013" : length === "short" ? "\u2013 withheld" : "\u2013 consensus withheld";
  }
  if (tile.bullBps === null) {
    return length === "minimal" ? "\u2013" : length === "short" ? "\u2013 none counted" : "\u2013 no counted theses";
  }
  const bucket = consensusBucket(tile.bullBps);
  const glyph = bucketGlyph(bucket);
  if (length === "minimal") {
    return `${glyph} ${formatPercent(tile.bullBps)}`;
  }
  const share = bucket === "mixed" || length === "short" ? formatPercent(tile.bullBps) : `${formatPercent(tile.bullBps)} bull`;
  return `${glyph} ${share} \u00B7 n ${formatCount(tile.counted)}`;
}

/** `▼ 18 pts to 44% bull`. */
export function shiftLabel(changeBps: Bps, bullBps: Bps): string {
  const glyph = changeBps < 0 ? "\u25BC" : "\u25B2";
  return `${glyph} ${formatCount(Math.abs(Math.round(changeBps / 100)))} pts to ${formatPercent(bullBps)} bull`;
}

/**
 * Maps prices in micro-units onto [from, to] so the current price and the p25–p75 target band fit with padding.
 * A flat consensus (all three equal) still gets a visible range: the padding is at least 5% of the price, or one unit.
 */
export function targetScale(nowMicros: number, p25Micros: number, p75Micros: number, from: number, to: number): (micros: number) => number {
  const low = Math.min(nowMicros, p25Micros);
  const high = Math.max(nowMicros, p75Micros);
  const pad = Math.max((high - low) * 0.35, Math.abs(high) * 0.05, 1_000_000);
  return (micros) => from + ((micros - (low - pad)) / (high - low + 2 * pad)) * (to - from);
}

