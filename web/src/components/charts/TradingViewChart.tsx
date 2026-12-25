"use client";

import { usePathname } from "next/navigation";
import { useEffect, useRef, useState } from "react";
import { siteBaseFor } from "@/lib/sitePaths";
import { tradingViewChartUrl, tradingViewSymbol, tradingViewSymbolUrl } from "@/lib/tradingView";
import card from "@/components/ui/Card.module.css";
import styles from "./TradingViewChart.module.css";

/**
 * TradingView's price chart for a listing, in a sandboxed frame from TradingView's own origin. Nothing is requested
 * from TradingView until the reader asks for the chart, because it then receives their IP address. Shows nothing for
 * a listing TradingView has no known code for, and nothing on sample pages, whose prices are made up.
 */
export function TradingViewChart({ listing }: { readonly listing: string }) {
  const [shown, setShown] = useState(false);
  const frame = useRef<HTMLIFrameElement>(null);
  const base = siteBaseFor(usePathname());
  const symbol = tradingViewSymbol(listing);

  // The button the reader pressed is gone, so focus goes to what replaced it.
  useEffect(() => {
    if (shown) {
      frame.current?.focus({ preventScroll: true });
    }
  }, [shown]);

  if (symbol === null || base !== "") {
    return null;
  }
  return (
    <section className={`${card.card} ${styles.panel}`} aria-labelledby="tradingview-title">
      <div className={card.header}>
        <h2 id="tradingview-title" className={card.title}>
          Price chart
        </h2>
        <a className={card.aside} href={tradingViewSymbolUrl(symbol)} target="_blank" rel="noopener noreferrer nofollow">
          {symbol} by TradingView
        </a>
      </div>
      {shown ? (
        <iframe
          ref={frame}
          className={styles.frame}
          src={tradingViewChartUrl(symbol)}
          title={`${symbol} price chart by TradingView`}
          sandbox="allow-scripts allow-same-origin allow-popups allow-popups-to-escape-sandbox"
          referrerPolicy="origin"
        />
      ) : (
        <button type="button" className={styles.button} onClick={() => setShown(true)}>
          Show price chart
        </button>
      )}
      <p className={styles.note}>
        {shown ? "This chart comes from TradingView, which receives" : "The chart loads from TradingView, which then receives"} your IP address and browser details. Quorix does not check its prices, and
        does not use them to judge claims.
      </p>
    </section>
  );
}
