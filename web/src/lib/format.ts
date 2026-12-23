import type { Bps, IsoDate, Micros } from "@/lib/api/models";

/**
 * Display formatting for platform units. Prices arrive as integer micro-units and probabilities as
 * basis points; these helpers are the only place they become strings. Output is locale-fixed
 * (en-US numbers, en-GB style dates) so server and client renders match exactly.
 */

const MICROS_PER_UNIT = 1_000_000;
const MINUS = "\u2212";
const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"] as const;

/** Converts micro-units to a floating-point amount, for charts only. */
export function microsToNumber(micros: Micros): number {
  return micros / MICROS_PER_UNIT;
}

/** `184_200_000` → `$184.20`. `fractionDigits: 0` gives `$184`; a larger `maxFractionDigits` keeps the places a price has. */
export function formatPrice(micros: Micros, currency = "USD", fractionDigits = 2, maxFractionDigits = fractionDigits): string {
  return new Intl.NumberFormat("en-US", {
    style: "currency",
    currency,
    minimumFractionDigits: fractionDigits,
    maximumFractionDigits: maxFractionDigits,
  }).format(microsToNumber(micros));
}

/** `6_800` → `68%`; `3_210, 1` → `32.1%`. Negative values use a true minus sign. */
export function formatPercent(bps: Bps, fractionDigits = 0): string {
  return `${formatNumber(bps / 100, fractionDigits)}%`;
}

/** `6_200` → `0.62`. */
export function formatProbability(bps: Bps): string {
  return (bps / 10_000).toFixed(2);
}

/** `2_270` → `+22.7 pts`: a difference between two percentages, in percentage points. */
export function formatPoints(bps: Bps, fractionDigits = 1): string {
  return `${formatSigned(bps / 100, fractionDigits)} pts`;
}

/** `6.2` → `+6.2`, `-6.2` → `−6.2`, `0` → `0.0`. */
export function formatSigned(value: number, fractionDigits = 1): string {
  const rounded = Number(value.toFixed(fractionDigits));
  if (rounded > 0) {
    return `+${rounded.toFixed(fractionDigits)}`;
  }
  return formatNumber(rounded, fractionDigits);
}

/** Fixed-digit number with a true minus sign and thousands separators. */
export function formatNumber(value: number, fractionDigits = 0): string {
  const text = new Intl.NumberFormat("en-US", {
    minimumFractionDigits: fractionDigits,
    maximumFractionDigits: fractionDigits,
  }).format(Math.abs(value));
  return value < 0 && Number(text.replace(/,/g, "")) !== 0 ? `${MINUS}${text}` : text;
}

/** `1284` → `1,284`. */
export function formatCount(value: number): string {
  return formatNumber(value, 0);
}

function parseIsoDate(date: IsoDate): { year: number; month: number; day: number } {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(date);
  if (!match) {
    throw new RangeError(`Not an ISO date: "${date}"`);
  }
  return { year: Number(match[1]), month: Number(match[2]), day: Number(match[3]) };
}

function monthName(month: number): string {
  const name = MONTHS[month - 1];
  if (name === undefined) {
    throw new RangeError(`Month out of range: ${month}`);
  }
  return name;
}

/** `2026-12-18` → `18 Dec 2026`. */
export function formatDate(date: IsoDate): string {
  const { year, month, day } = parseIsoDate(date);
  return `${day} ${monthName(month)} ${year}`;
}

/** `2027-03-17` → `17 Mar`. */
export function formatDayMonth(date: IsoDate): string {
  const { month, day } = parseIsoDate(date);
  return `${day} ${monthName(month)}`;
}

/** `2026-09-17` → `Sep 2026`. */
export function formatMonthYear(date: IsoDate): string {
  const { year, month } = parseIsoDate(date);
  return `${monthName(month)} ${year}`;
}

/** `2026-09-17` → `Sep`. */
export function formatMonth(date: IsoDate): string {
  return monthName(parseIsoDate(date).month);
}

/** Whole days from `from` to `to` (both UTC calendar dates); negative when `to` is earlier. */
export function daysBetween(from: IsoDate, to: IsoDate): number {
  const day = 24 * 60 * 60 * 1000;
  return Math.round((Date.parse(`${to.slice(0, 10)}T00:00:00Z`) - Date.parse(`${from.slice(0, 10)}T00:00:00Z`)) / day);
}

/** `2026-12-18T21:00:00Z` → `18 Dec 2026 21:00 UTC`. */
export function formatUtcDateTime(instant: string): string {
  const value = new Date(instant);
  if (Number.isNaN(value.getTime())) {
    throw new RangeError(`Not an ISO instant: "${instant}"`);
  }
  const iso = value.toISOString();
  return `${formatDate(iso.slice(0, 10))} ${iso.slice(11, 16)} UTC`;
}

/** `2026-12-18T21:00:57.1234567Z` → `18 Dec 2026 21:00:57.1234567 UTC`: every digit of the instant, which a `Date` would cut to milliseconds. */
export function formatExactUtcDateTime(instant: string): string {
  const match = /^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2})(:\d{2}(?:\.\d+)?)?(Z|[+-]\d{2}:\d{2})$/.exec(instant);
  const minute = new Date(match ? `${match[1] ?? ""}${match[3] ?? ""}` : Number.NaN);
  if (match === null || Number.isNaN(minute.getTime())) {
    throw new RangeError(`Not an ISO instant: "${instant}"`);
  }
  const iso = minute.toISOString();
  return `${formatDate(iso.slice(0, 10))} ${iso.slice(11, 16)}${match[2] ?? ":00"} UTC`;
}

/** `9f3a…c21e`: first and last four characters of a hash. */
export function shortHash(hash: string): string {
  return hash.length <= 9 ? hash : `${hash.slice(0, 4)}\u2026${hash.slice(-4)}`;
}

/** `"549045529376456705"` → `549,045,529,376,456,705`: groups a decimal-string index exactly, never through a number. Anything else is returned unchanged. */
export function formatIndex(index: string): string {
  return /^\d+$/.test(index) ? index.replace(/\B(?=(\d{3})+(?!\d))/g, ",") : index;
}

/** Pluralises a count: `formatQuantity(1, "critique")` → `1 critique`. */
export function formatQuantity(count: number, singular: string, plural = `${singular}s`): string {
  return `${formatCount(count)} ${count === 1 ? singular : plural}`;
}

/** A count that may be a lower bound: `formatAtLeast(200, "critique", true)` → `200+ critiques`. */
export function formatAtLeast(count: number, singular: string, limited: boolean): string {
  return limited ? `${formatCount(count)}+ ${singular}s` : formatQuantity(count, singular);
}

/** `1_150` → `11.5 pts`: an unsigned spread in percentage points. */
export function formatSpread(bps: Bps, fractionDigits = 1): string {
  return `${formatNumber(Math.abs(bps) / 100, fractionDigits)} pts`;
}
