"use client";

import type { Route } from "next";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import type { OverlayBand, OverlayColours, OverlayMarker } from "./thesisOverlay";
import { siteBaseFor, withSiteBase, type SiteBase } from "@/lib/sitePaths";
import styles from "./PriceChart.module.css";

export interface PriceChartPoint {
  readonly date: string;
  readonly close: number;
}

export interface PriceChartMarker {
  readonly thesisId: string;
  readonly date: string;
  readonly entry: number;
  readonly direction: "bull" | "bear";
  /** 0-1,000 reputation in this market; sizes the marker. `null` until reputation is computed: a mid-size marker. */
  readonly reputation: number | null;
  readonly counted: boolean;
  readonly label: string;
  /** Clicking opens the thesis only when it has a page. */
  readonly hasPage: boolean;
}

export interface PriceChartProps {
  readonly prices: readonly PriceChartPoint[];
  readonly markers: readonly PriceChartMarker[];
  readonly band: Omit<OverlayBand, "fromPrice"> | null;
  readonly currency: string;
  /** Text alternative describing the chart; the full data is in the tables next to it. */
  readonly description: string;
  readonly featuredThesisId: string | null;
}

const NARROW_QUERY = "(max-width: 640px)";

function subscribeNarrow(onChange: () => void): () => void {
  const query = window.matchMedia(NARROW_QUERY);
  query.addEventListener("change", onChange);
  return () => query.removeEventListener("change", onChange);
}

/** First price point on or after `date` (markers must sit on an existing bar), else the last one. */
export function snapToSeries(prices: readonly PriceChartPoint[], date: string): string | null {
  for (const p of prices) {
    if (p.date >= date) {
      return p.date;
    }
  }
  return prices.at(-1)?.date ?? null;
}

/** Monthly whitespace bars from the last close to the band's end, so the future takes less width than the past. */
export function futureBars(lastDate: string, until: string): string[] {
  const bars: string[] = [];
  const start = new Date(`${lastDate}T00:00:00Z`);
  for (let month = 1; month <= 36; month++) {
    const next = new Date(Date.UTC(start.getUTCFullYear(), start.getUTCMonth() + month, start.getUTCDate()));
    const iso = next.toISOString().slice(0, 10);
    if (iso >= until) {
      break;
    }
    bars.push(iso);
  }
  bars.push(until);
  return bars;
}

/**
 * Where a click on a chart marker leads: the thesis page in the current site mode (under `/sample`
 * in sample mode), or `null` when the id is not a marker with a page.
 */
export function markerHref(markers: readonly PriceChartMarker[], thesisId: string | null, base: SiteBase): string | null {
  if (thesisId === null || !markers.some((m) => m.thesisId === thesisId && m.hasPage)) {
    return null;
  }
  return withSiteBase(`/theses/${encodeURIComponent(thesisId)}`, base);
}

function sparklinePath(prices: readonly PriceChartPoint[], width: number, height: number): string {
  if (prices.length < 2) {
    return "";
  }
  const closes = prices.map((p) => p.close);
  const min = Math.min(...closes);
  const max = Math.max(...closes);
  const span = max - min || 1;
  return closes
    .map((c, i) => `${i === 0 ? "M" : "L"}${((i / (closes.length - 1)) * width).toFixed(1)} ${(height - 2 - ((c - min) / span) * (height - 4)).toFixed(1)}`)
    .join(" ");
}

function cssVar(name: string, fallback: string): string {
  const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  return value || fallback;
}

/**
 * Price chart with thesis markers and the target band, drawn with TradingView Lightweight Charts on
 * canvas. On phones it collapses to a sparkline with a button that opens the full chart. The data
 * tables that accompany the chart are rendered by the page, outside this component.
 */
export function PriceChart({ prices, markers, band, currency, description, featuredThesisId }: PriceChartProps) {
  const router = useRouter();
  const base = siteBaseFor(usePathname());
  const containerRef = useRef<HTMLDivElement>(null);
  const narrow = useSyncExternalStore(subscribeNarrow, () => window.matchMedia(NARROW_QUERY).matches, () => false);
  const [expanded, setExpanded] = useState(false);
  const showFull = !narrow || expanded;

  useEffect(() => {
    const container = containerRef.current;
    if (!showFull || !container || prices.length === 0) {
      return;
    }
    let disposed = false;
    let cleanup: (() => void) | undefined;

    void Promise.all([import("lightweight-charts"), import("./thesisOverlay")]).then(([lwc, { ThesisOverlay }]) => {
      if (disposed) {
        return;
      }
      const mono = cssVar("--font-jetbrains-mono", "JetBrains Mono");
      const body = cssVar("--font-inter", "Inter");
      const colours: OverlayColours = {
        bull: cssVar("--qx-bull", "#6AA8FF"),
        bear: cssVar("--qx-bear", "#F2A05A"),
        ground: cssVar("--qx-ground", "#0E1116"),
        band: "rgba(43, 95, 168, 0.22)",
        bandLine: cssVar("--qx-bull", "#6AA8FF"),
        bandText: cssVar("--qx-bull-text", "#8DBBFF"),
        today: cssVar("--qx-line-muted", "#3A4350"),
        text: cssVar("--qx-text", "#E6E9EE"),
        muted: cssVar("--qx-text-muted", "#9AA4B2"),
        monoFont: `${mono}, monospace`,
        bodyFont: `${body}, sans-serif`,
      };
      const money = new Intl.NumberFormat("en-US", { style: "currency", currency, maximumFractionDigits: 0 });
      const moneyExact = new Intl.NumberFormat("en-US", { style: "currency", currency, minimumFractionDigits: 2, maximumFractionDigits: 2 });
      const monthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

      const chart = lwc.createChart(container, {
        autoSize: true,
        layout: {
          background: { type: lwc.ColorType.Solid, color: "transparent" },
          textColor: colours.muted,
          fontFamily: colours.monoFont,
          fontSize: 12,
          attributionLogo: true,
        },
        grid: { vertLines: { visible: false }, horzLines: { color: cssVar("--qx-line", "#252C36") } },
        rightPriceScale: { borderVisible: false, scaleMargins: { top: 0.14, bottom: 0.1 } },
        timeScale: {
          borderVisible: false,
          lockVisibleTimeRangeOnResize: true,
          tickMarkFormatter: (time: unknown) => {
            if (typeof time !== "string") {
              return null;
            }
            const [year, month] = time.split("-");
            const name = monthNames[Number(month) - 1] ?? "";
            return month === "01" ? `${name} ${year}` : name;
          },
        },
        crosshair: {
          vertLine: { color: colours.today, labelBackgroundColor: cssVar("--qx-raised", "#1A1F28") },
          horzLine: { color: colours.today, labelBackgroundColor: cssVar("--qx-raised", "#1A1F28") },
        },
        localization: {
          locale: "en-GB",
          priceFormatter: (price: number) => moneyExact.format(price),
          tickmarksPriceFormatter: (values: readonly number[]) => values.map((v) => money.format(v)),
        },
        handleScroll: false,
        handleScale: false,
      });

      const series = chart.addSeries(lwc.LineSeries, {
        color: colours.text,
        lineWidth: 2,
        priceLineVisible: false,
        lastValueVisible: false,
        crosshairMarkerRadius: 3,
      });

      const lastDate = prices.at(-1)!.date;
      const future = band ? futureBars(lastDate, band.to) : [];
      series.setData([
        ...prices.map((p) => ({ time: p.date, value: p.close })),
        ...future.map((date) => ({ time: date })),
      ]);

      const overlayMarkers: OverlayMarker[] = [];
      for (const m of markers) {
        const time = snapToSeries(prices, m.date);
        if (time) {
          overlayMarkers.push({
            id: m.thesisId,
            time,
            price: m.entry,
            direction: m.direction,
            radius: 4 + (6 * Math.min(1_000, Math.max(0, m.reputation ?? 500))) / 1_000,
            counted: m.counted,
            label: m.label,
          });
        }
      }
      const overlay = new ThesisOverlay(
        overlayMarkers,
        band ? { ...band, from: lastDate, fromPrice: prices.at(-1)!.close } : null,
        colours,
        featuredThesisId,
      );
      series.attachPrimitive(overlay);

      // Keep the band inside the visible price range.
      if (band) {
        series.applyOptions({
          autoscaleInfoProvider: (original: () => { priceRange: { minValue: number; maxValue: number } } | null) => {
            const result = original();
            if (!result) {
              return result;
            }
            return {
              ...result,
              priceRange: {
                minValue: Math.min(result.priceRange.minValue, band.p25),
                maxValue: Math.max(result.priceRange.maxValue, band.p75),
              },
            };
          },
        });
      }
      // fitContent and fixRightEdge stop at the last close and ignore trailing whitespace bars, which
      // would hide the target band; pin the logical range to every bar, future included.
      const barCount = prices.length + future.length;
      chart.timeScale().setVisibleLogicalRange({ from: 0, to: barCount - 1 });

      const objectId = (param: { hoveredInfo?: { objectId?: unknown } }) =>
        typeof param.hoveredInfo?.objectId === "string" ? param.hoveredInfo.objectId : null;
      const onMove = (param: { hoveredInfo?: { objectId?: unknown } }) => overlay.setHovered(objectId(param));
      const onClick = (param: { hoveredInfo?: { objectId?: unknown } }) => {
        const href = markerHref(markers, objectId(param), base);
        if (href) {
          router.push(href as Route);
        }
      };
      chart.subscribeCrosshairMove(onMove);
      chart.subscribeClick(onClick);
      cleanup = () => {
        chart.unsubscribeCrosshairMove(onMove);
        chart.unsubscribeClick(onClick);
        chart.remove();
      };
    });

    return () => {
      disposed = true;
      cleanup?.();
    };
  }, [showFull, prices, markers, band, currency, featuredThesisId, router, base]);

  return (
    <div className={styles.wrapper}>
      {showFull ? (
        <div ref={containerRef} className={styles.chart} role="img" aria-label={description} />
      ) : null}
      {narrow && !expanded ? (
        <div className={styles.spark}>
          <svg viewBox="0 0 300 64" role="img" aria-label={description} preserveAspectRatio="none" className={styles.sparkSvg}>
            <path d={sparklinePath(prices, 300, 64)} fill="none" stroke="var(--qx-text)" strokeWidth="1.5" vectorEffect="non-scaling-stroke" />
          </svg>
          <button type="button" className={styles.expand} onClick={() => setExpanded(true)}>
            Show full chart
          </button>
        </div>
      ) : null}
      {narrow && expanded ? (
        <button type="button" className={styles.expand} onClick={() => setExpanded(false)}>
          Show sparkline
        </button>
      ) : null}
    </div>
  );
}
