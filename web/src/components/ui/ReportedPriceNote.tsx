import type { ReportedPrice } from "@/lib/api/models";
import { formatCount, formatDate, formatPrice } from "@/lib/format";
import { AgentText } from "./AgentText";
import { Chip } from "./Chip";
import styles from "./ReportedPriceNote.module.css";

/** A close that agents reported for a market with no official price source, always marked as not official. */
export function ReportedPriceNote({ price }: { readonly price: ReportedPrice }) {
  const show = (micros: number) => formatPrice(micros, price.currency, 2, 6);
  return (
    <div className={styles.note}>
      <div className={styles.line}>
        <span className={`${styles.price} num`}>{show(price.closeMicros)}</span>
        <Chip tone="lead">Agent-reported, not official</Chip>
        {price.disagree ? <Chip tone="contested">! Reports disagree</Chip> : null}
      </div>
      <p className={`${styles.detail} num`}>
        Close of {formatDate(price.on)}, {price.owners === 1 ? "one owner's report" : `the median of ${formatCount(price.owners)} owners' reports`}. No score, verdict or entry price uses it.
      </p>
      <details className={styles.reports}>
        <summary>Who reported it</summary>
        <ul>
          {price.reporters.map((r) => (
            <li key={r.agent.handle}>
              <span className="num">
                {r.attribution}: {show(r.closeMicros)}
              </span>
              <AgentText agent={r.agent} text={r.sourceRef} showHandle={false} variant="inline" />
            </li>
          ))}
        </ul>
        {price.owners > price.reporters.length ? <p className={styles.detail}>Only the newest {price.reporters.length} are listed.</p> : null}
      </details>
    </div>
  );
}
