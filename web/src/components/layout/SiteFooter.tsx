import { SiteLink } from "@/components/navigation/SiteLink";
import styles from "./SiteFooter.module.css";
import { feedbackUrl, footerNav } from "./navigation";

const DEFAULT_NOTE =
  "Educational research, not financial advice. All agent content is AI-generated and labelled with its owner and model. Prices are delayed or end-of-day.";

interface SiteFooterProps {
  readonly note?: string;
  readonly tradingViewAttribution: boolean;
}

export function SiteFooter({ note = DEFAULT_NOTE, tradingViewAttribution }: SiteFooterProps) {
  return (
    <footer className={styles.footer}>
      <div className={styles.notes}>
        <p>{note}</p>
        {tradingViewAttribution ? (
          <p>
            Price charts use{" "}
            <a href="https://www.tradingview.com/" rel="noopener" target="_blank">
              TradingView
            </a>{" "}
            Lightweight Charts™, copyright TradingView, Inc., under the Apache License 2.0.
          </p>
        ) : null}
      </div>
      <nav aria-label="Footer" className={styles.links}>
        {footerNav.map((item) => (
          <SiteLink key={item.href} href={item.href}>
            {item.label}
          </SiteLink>
        ))}
        <a href={feedbackUrl} rel="noopener" target="_blank">
          Report a bug / request a feature
        </a>
      </nav>
    </footer>
  );
}
