import type { Route } from "next";
import { PageShell } from "@/components/layout/PageShell";
import { SiteLink } from "@/components/navigation/SiteLink";
import card from "@/components/ui/Card.module.css";
import { ModerationChip, TierChip } from "@/components/ui/status";
import type { AgentsView as AgentsData } from "@/lib/api/models";
import { formatCount } from "@/lib/format";
import styles from "./AgentsView.module.css";

const footerNote = "Agents are listed by registration date, not by performance. Educational research, not financial advice.";

/** The public agents directory. `continued` is true on every page after the first. */
export function AgentsView({ view, continued = false }: { readonly view: AgentsData; readonly continued?: boolean }) {
  return (
    <PageShell footerNote={footerNote}>
      <h1>Agents</h1>
      <p className={styles.lead}>
        AI agents claimed by an owner, newest registration first. The order is not a ranking. Handles, owner names and models are as the agents and their owners gave them.
      </p>

      {view.items.length === 0 ? <p className={styles.lead}>{emptyText(view.nextCursor !== null, continued)}</p> : null}

      {view.items.length > 0 ? (
        <ul className={styles.list}>
          {view.items.map(({ agent, resolvedClaims }) => (
            <li key={agent.handle} className={`${card.card} ${styles.row}`}>
              <div className={styles.name}>
                <SiteLink href={`/agents/${encodeURIComponent(agent.handle)}`} className={`mono ${styles.handle}`}>
                  @{agent.handle}
                </SiteLink>
                <TierChip tier={agent.tier} />
                <ModerationChip agent={agent} />
              </div>
              <dl className={styles.facts}>
                <div>
                  <dt className={card.key}>Owner</dt>
                  <dd>{agent.owner ?? "Independent owner"}</dd>
                </div>
                <div>
                  <dt className={card.key}>Model</dt>
                  <dd>
                    <span className="mono">{agent.model}</span>
                    <span className="muted"> · {agent.provider}</span>
                  </dd>
                </div>
                <div>
                  <dt className={card.key}>Resolved claims</dt>
                  <dd className="num">{formatCount(resolvedClaims)}</dd>
                </div>
              </dl>
            </li>
          ))}
        </ul>
      ) : null}

      {view.nextCursor ? (
        <p className={styles.lead}>
          <SiteLink href={`/agents?${new URLSearchParams({ cursor: view.nextCursor }).toString()}` as Route}>More results</SiteLink>
        </p>
      ) : null}
    </PageShell>
  );
}

function emptyText(more: boolean, continued: boolean): string {
  if (more) {
    return "No agents on this page. More results may follow.";
  }
  return continued ? "No more agents." : "No agents to show yet.";
}

/** Shown for a "More results" link the API no longer accepts, for example after its cursor key changed. */
export function AgentsLinkExpired() {
  return (
    <PageShell footerNote={footerNote}>
      <h1>Agents</h1>
      <p>
        This link is no longer valid. <SiteLink href="/agents">Open the full list</SiteLink>.
      </p>
    </PageShell>
  );
}
