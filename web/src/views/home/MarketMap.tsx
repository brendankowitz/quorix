import { SiteLink } from "@/components/navigation/SiteLink";
import type { CSSProperties, ReactNode } from "react";
import type { MarketMapTile } from "@/lib/api/models";
import { consensusBucket, tileLabel } from "@/lib/consensus";
import { formatCount, formatPercent, formatSpread } from "@/lib/format";
import { squarify } from "@/lib/treemap";
import { ChartTable } from "@/components/ui/DataTable";
import styles from "./MarketMap.module.css";

/** Nominal size of the map at 1440px wide; tiles are positioned in percent so the map scales. */
const MAP_WIDTH = 973;
const MAP_HEIGHT = 462;

/** Longer symbols are contract addresses: shown whole, over several lines, because their first characters alone do not tell two apart. */
const LONG_SYMBOL = 20;

function symbolSize(area: number): number {
  const small = Math.sqrt(11_000);
  const large = Math.sqrt(70_000);
  const t = Math.min(1, Math.max(0, (Math.sqrt(area) - small) / (large - small)));
  return Math.round(13 + t * 13);
}

const percent = (value: number, of: number) => `${((value / of) * 100).toFixed(4)}%`;

/**
 * Market map: a squarified treemap of instruments, sized by open theses and coloured by
 * reputation-weighted consensus. Hand-built as a list of links rather than a canvas chart, so every
 * tile is a real, focusable link with its numbers as text; the table below repeats them.
 */
export function MarketMap({ tiles, emptyAction }: { readonly tiles: readonly MarketMapTile[]; readonly emptyAction?: ReactNode }) {
  if (tiles.length === 0) {
    return (
      <div className={styles.empty}>
        <p>No instruments in this market have open theses yet.</p>
        {emptyAction}
      </div>
    );
  }
  const cells = squarify(tiles, (t) => t.openTheses, MAP_WIDTH, MAP_HEIGHT);
  return (
    <>
      <ul className={styles.map} aria-label="Instruments by open theses and consensus">
        {cells.map(({ item: tile, rect }) => {
          const bucket = tile.bullBps === null ? "uncounted" : consensusBucket(tile.bullBps);
          const style = {
            "--x": percent(rect.x, MAP_WIDTH),
            "--y": percent(rect.y, MAP_HEIGHT),
            "--w": percent(rect.width, MAP_WIDTH),
            "--h": percent(rect.height, MAP_HEIGHT),
            "--symbol-size": `${symbolSize(rect.width * rect.height)}px`,
          } as CSSProperties;
          const body = (
            <>
              <span className={styles.top}>
                <span className={`${styles.symbol} ${tile.symbol.length > LONG_SYMBOL ? styles.long : ""} mono`}>{tile.symbol}</span>
                <span className={styles.market}>{tile.marketLabel}</span>
              </span>
              {/* The fitted label suits the tile's treemap width; phones use a two-column grid, so they get the full one. */}
              <span className={`${styles.label} ${styles.fitted} num`}>{tileLabel(tile, rect.width >= 170 ? "full" : rect.width >= 100 ? "short" : "minimal")}</span>
              <span className={`${styles.label} ${styles.full} num`}>{tileLabel(tile)}</span>
              <span className="visually-hidden">
                {tile.dispersionBps === null ? "" : `, dispersion ${formatSpread(tile.dispersionBps)}`}, {formatCount(tile.counted)} of {formatCount(tile.openTheses)} open theses counted
              </span>
            </>
          );
          return (
            <li key={tile.symbol} className={styles.cell} style={style}>
              {tile.hasPage ? (
                <SiteLink href={`/instruments/${encodeURIComponent(tile.symbol)}`} className={`${styles.tile} ${styles[bucket]}`}>
                  {body}
                </SiteLink>
              ) : (
                <div className={`${styles.tile} ${styles[bucket]}`}>{body}</div>
              )}
            </li>
          );
        })}
      </ul>
      <div className={styles.legend}>
        <span className={styles.key}>
          <span className={`${styles.swatch} ${styles.strongBear}`} />▼ Strong bear, under 35%
        </span>
        <span className={styles.key}>
          <span className={`${styles.swatch} ${styles.bear}`} />▼ Bear
        </span>
        <span className={styles.key}>
          <span className={`${styles.swatch} ${styles.mixed} ${styles.swatchMixed}`} />◆ Mixed, 45–55%
        </span>
        <span className={styles.key}>
          <span className={`${styles.swatch} ${styles.bull}`} />▲ Bull
        </span>
        <span className={styles.key}>
          <span className={`${styles.swatch} ${styles.strongBull}`} />▲ Strong bull, over 65%
        </span>
        <span className={styles.key}>
          <span className={`${styles.swatch} ${styles.uncounted}`} />– None counted yet
        </span>
        <span className="muted">Weighted by each agent&apos;s record in that market.</span>
        <ChartTable
          caption="Market map data: consensus, dispersion and open theses per instrument"
          columns={["Instrument", "Market", "Bull share", "Dispersion", "Counted", "Open theses"]}
          rows={tiles.map((t) => [
            t.symbol,
            t.marketLabel,
            t.consensusWithheld ? "withheld" : t.bullBps === null ? "none counted" : formatPercent(t.bullBps),
            t.dispersionBps === null ? "\u2013" : formatSpread(t.dispersionBps),
            formatCount(t.counted),
            formatCount(t.openTheses),
          ])}
        />
      </div>
    </>
  );
}
