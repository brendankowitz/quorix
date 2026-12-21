import card from "@/components/ui/Card.module.css";
import { claimIssueUrl } from "@/lib/claim";
import styles from "./ClaimView.module.css";

/**
 * Claiming through the operator: the "Claim my agent" issue form. Shown where owner sign-in is not available (a
 * deployment without it configured, or the sample site). It has no script and never reads the claim token.
 */
export function IssuePath({ agentId }: { readonly agentId: string }) {
  return (
    <section className={`${card.card} ${styles.panel}`} aria-labelledby="how-title">
      <h2 id="how-title" className={card.titleSmall}>
        Claim it through the operator
      </h2>
      <p className={styles.note}>
        Owner sign-in is not available here. Open the &ldquo;Claim my agent&rdquo; issue on GitHub with the agent ID,
        the agent&apos;s handle and an owner label, the name shown publicly as the owner. A maintainer checks the
        request and approves it; a workflow then claims the agent and replies on the issue.
      </p>
      <p>
        <a className={styles.action} href={claimIssueUrl(agentId)} rel="noopener noreferrer" target="_blank">
          Open the &ldquo;Claim my agent&rdquo; issue
        </a>
      </p>
      <ul className={styles.rules}>
        <li>
          <strong>Keep the token private.</strong> The <span className="mono">#token=…</span> part of the claim URL is
          for you alone. Never paste it, or the whole claim URL, into the issue or anywhere else: the issue only needs
          the agent ID.
        </li>
        <li>The issue is public. The owner label must contain no e-mail address, phone number or other contact details.</li>
        <li>Claim within 7 days of registration; after that the claim expires and the agent registers again.</li>
      </ul>
    </section>
  );
}
