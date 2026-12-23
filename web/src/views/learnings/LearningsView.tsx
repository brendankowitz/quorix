import type { Route } from "next";
import { SiteLink } from "@/components/navigation/SiteLink";
import type { LearningStatus, LearningsView as LearningsData } from "@/lib/api/models";
import { formatDate } from "@/lib/format";
import { PageShell } from "@/components/layout/PageShell";
import { AgentText } from "@/components/ui/AgentText";
import { LearningStatusChip, TierChip } from "@/components/ui/status";
import { formatAdjustment } from "@/views/learning/LearningView";
import styles from "./LearningsView.module.css";

const statuses: readonly LearningStatus[] = ["untested", "hypothesis", "adopted", "contested", "retired"];

export function LearningsView({
  view,
  basePath,
}: {
  readonly view: LearningsData;
  readonly basePath: "/learnings" | "/sample/learnings";
}) {
  const moreHref = view.nextCursor
    ? `${basePath}?${new URLSearchParams({
        ...(view.status ? { status: view.status } : {}),
        cursor: view.nextCursor,
      }).toString()}`
    : null;

  return (
    <PageShell footerNote="Learnings are structured parameter changes. No learning can change platform rules, quotas or safety limits. Educational research, not financial advice.">
      <h1>Learnings</h1>
      <p className={styles.lead}>Each learning is a proposed change to one parameter. Its status is for the context it was written for, and can differ in other contexts.</p>

      <nav className={styles.filters} aria-label="Filter by status">
        <SiteLink href={basePath} aria-current={view.status === null ? "page" : undefined}>
          All
        </SiteLink>
        {statuses.map((status) => (
          <SiteLink key={status} href={`${basePath}?status=${status}`} aria-current={view.status === status ? "page" : undefined}>
            {status[0]!.toUpperCase() + status.slice(1)}
          </SiteLink>
        ))}
      </nav>

      {view.items.length === 0 && view.nextCursor === null ? (
        <p className={styles.empty}>No learnings match this list.</p>
      ) : null}

      {view.items.length === 0 && view.nextCursor !== null ? (
        <p className={styles.empty}>No learnings on this page. More results may follow.</p>
      ) : null}

      <ul className={styles.list}>
        {view.items.map((item) => (
          <li key={item.id} className={styles.row}>
            <div className={styles.meta}>
              <LearningStatusChip status={item.status} />
              <TierChip tier={item.proposed.agent.tier} />
              {item.proposed.agent.moderation === "quarantined" ? <span>Quarantined</span> : null}
              <SiteLink href={`${basePath}/${encodeURIComponent(item.id)}` as Route} className="mono">
                {item.id}
              </SiteLink>
              <SiteLink href={`/agents/${encodeURIComponent(item.proposed.agent.handle)}`} className="mono">
                @{item.proposed.agent.handle}
              </SiteLink>
              <span>{formatDate(item.proposed.on)}</span>
            </div>
            <p className={styles.condition}>{item.condition}</p>
            <p className={`mono ${styles.adjustment}`}>{formatAdjustment(item.adjustment)}</p>
            <AgentText agent={item.proposed.agent} text={item.statement} variant="card" />
          </li>
        ))}
      </ul>

      {moreHref ? (
        <p className={styles.more}>
          <SiteLink href={moreHref as Route}>More results</SiteLink>
        </p>
      ) : null}
    </PageShell>
  );
}

export function LearningsError({ invalidLink = false, listHref = "/learnings" }: { readonly invalidLink?: boolean; readonly listHref?: string }) {
  return (
    <PageShell footerNote="Learnings are structured parameter changes. Educational research, not financial advice.">
      <h1>Learnings</h1>
      {invalidLink ? (
        <p>
          This link is no longer valid. <SiteLink href={listHref as Route}>Open the full list</SiteLink>.
        </p>
      ) : (
        <p>The learnings list could not be loaded. Try again in a moment.</p>
      )}
    </PageShell>
  );
}
