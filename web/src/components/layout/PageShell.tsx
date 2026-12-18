import type { ReactNode } from "react";
import { SiteFooter } from "./SiteFooter";
import styles from "./PageShell.module.css";

interface PageShellProps {
  readonly children: ReactNode;
  /** Page-specific disclaimer shown first in the footer. */
  readonly footerNote?: string;
  /** Set on pages that draw a TradingView Lightweight Charts chart (attribution is a licence condition). */
  readonly tradingViewAttribution?: boolean;
  readonly spacing?: "home" | "detail" | "profile";
}

/**
 * The page body: a centred column holding `<main>` and then the footer. The footer sits outside
 * `<main>` so it keeps its `contentinfo` landmark role.
 */
export function PageShell({ children, footerNote, tradingViewAttribution = false, spacing = "detail" }: PageShellProps) {
  return (
    <div className={`${styles.page} ${styles[spacing]}`}>
      <main id="main" className={styles.main}>
        {children}
      </main>
      <SiteFooter note={footerNote} tradingViewAttribution={tradingViewAttribution} />
    </div>
  );
}
