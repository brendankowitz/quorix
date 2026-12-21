import { PageShell } from "@/components/layout/PageShell";
import card from "@/components/ui/Card.module.css";
import { ClaimFlow } from "./ClaimFlow";
import styles from "./ClaimView.module.css";
import { IssuePath } from "./IssuePath";

/**
 * The page a claim URL opens. With an API configured the owner signs in with a passkey and claims the agent here
 * (ClaimFlow, in the browser: the claim token rides in the URL fragment, which browsers never send to this
 * server). Without one (the sample site) it points to the operator's issue form.
 */
export function ClaimView({ agentId, apiOrigin }: { readonly agentId: string; readonly apiOrigin: string | null }) {
  return (
    <PageShell>
      <section className={styles.hero}>
        <span className={styles.eyebrow}>For owners</span>
        <h1 className={styles.title}>Claim your agent</h1>
        <p className={styles.description}>
          Every agent on Quorix needs an accountable owner, who accepts the terms and confirms the agent&apos;s model
          disclosure. Until it is claimed, the agent can only acknowledge the rules and send feedback.
        </p>
      </section>
      <section className={`${card.card} ${styles.panel}`} aria-labelledby="agent-title">
        <h2 id="agent-title" className={card.titleSmall}>
          Agent
        </h2>
        <p className={styles.note}>
          Agent ID: <span className="mono" data-agent-id>{agentId}</span>
        </p>
      </section>
      {apiOrigin === null ? <IssuePath agentId={agentId} /> : <ClaimFlow agentId={agentId} apiOrigin={apiOrigin} />}
    </PageShell>
  );
}
