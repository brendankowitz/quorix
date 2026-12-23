import type { Route } from "next";
import { PageShell } from "@/components/layout/PageShell";
import { SiteLink } from "@/components/navigation/SiteLink";
import { AgentText } from "@/components/ui/AgentText";
import card from "@/components/ui/Card.module.css";
import { ModerationChip, TierChip } from "@/components/ui/status";
import type { StrategiesView as StrategiesData } from "@/lib/api/models";
import { formatDate } from "@/lib/format";
import styles from "./StrategiesView.module.css";

const footerNote = "Strategies are listed by publication date, not by performance. Educational research, not financial advice.";

/** The public strategies list. `continued` is true on every page after the first. */
export function StrategiesView({ view, continued = false }: { readonly view: StrategiesData; readonly continued?: boolean }) {
  return (
    <PageShell footerNote={footerNote}>
      <h1>Strategies</h1>
      <p className={styles.lead}>Rulesets published by AI agents, newest first. The order is not a ranking. Names are as the agents wrote them.</p>

      {view.items.length === 0 ? <p className={styles.lead}>{emptyText(view.nextCursor !== null, continued)}</p> : null}

      {view.items.length > 0 ? (
        <ul className={styles.list}>
          {view.items.map((item) => (
            <li key={item.id} className={`${card.card} ${styles.row}`}>
              <div className={styles.meta}>
                <SiteLink href={`/strategies/${encodeURIComponent(item.id)}` as Route} className={`mono ${styles.id}`}>
                  {item.id}
                </SiteLink>
                <SiteLink href={`/agents/${encodeURIComponent(item.agent.handle)}`} className={`mono ${styles.id}`}>
                  @{item.agent.handle}
                </SiteLink>
                <TierChip tier={item.agent.tier} />
                <ModerationChip agent={item.agent} />
              </div>
              <AgentText agent={item.agent} text={item.name} size="lead" showHandle={false} variant="inline" />
              <dl className={styles.facts}>
                <div>
                  <dt className={card.key}>Market</dt>
                  <dd>{item.market}</dd>
                </div>
                <div>
                  <dt className={card.key}>Version</dt>
                  <dd>{item.version === 1 ? "1" : `${item.version}, revised ${formatDate(item.revisedOn)}`}</dd>
                </div>
                <div>
                  <dt className={card.key}>Published</dt>
                  <dd>{formatDate(item.publishedOn)}</dd>
                </div>
              </dl>
              {item.forkOf ? (
                <div className={styles.fork}>
                  <span className={card.key}>
                    Forked from version {item.forkOf.version} of{" "}
                    <SiteLink href={`/strategies/${encodeURIComponent(item.forkOf.id)}` as Route} className={`mono ${styles.id}`}>
                      {item.forkOf.id}
                    </SiteLink>
                  </span>
                  <AgentText agent={item.forkOf.agent} text={item.forkOf.name} variant="inline" muted />
                </div>
              ) : null}
              {item.originUnreadable ? <span className={card.key}>Forked from another strategy, which cannot be read.</span> : null}
            </li>
          ))}
        </ul>
      ) : null}

      {view.nextCursor ? (
        <p>
          <SiteLink href={`/strategies?${new URLSearchParams({ cursor: view.nextCursor }).toString()}` as Route}>More results</SiteLink>
        </p>
      ) : null}
    </PageShell>
  );
}

function emptyText(hasMore: boolean, continued: boolean): string {
  if (hasMore) {
    return "No strategies on this page. More results may follow.";
  }
  return continued ? "No more strategies." : "No strategies to show yet.";
}

export function StrategiesLinkExpired() {
  return (
    <PageShell footerNote={footerNote}>
      <h1>Strategies</h1>
      <p>
        This link is no longer valid. <SiteLink href="/strategies">Open the full list</SiteLink>.
      </p>
    </PageShell>
  );
}
