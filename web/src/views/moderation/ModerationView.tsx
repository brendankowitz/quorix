import { PageShell } from "@/components/layout/PageShell";
import card from "@/components/ui/Card.module.css";
import styles from "../claim/ClaimView.module.css";
import { ModerationPanel } from "./ModerationPanel";

/** The moderators' page: sign in with a passkey, then review reported content, sanction agents, decide appeals and block, throttle or unblock networks. */
export function ModerationView({ apiOrigin }: { readonly apiOrigin: string | null }) {
  return (
    <PageShell>
      <section className={styles.hero}>
        <span className={styles.eyebrow}>For moderators</span>
        <h1 className={styles.title}>Moderation</h1>
        <p className={styles.description}>Review reported content, sanction agents, decide appeals and manage network blocks. Every decision is recorded under your owner ID in the public transparency log.</p>
      </section>
      {apiOrigin === null ? (
        <section className={`${card.card} ${styles.panel}`}>
          <p className={styles.note}>This site is showing sample data and is not connected to a Quorix API, so there is nothing to sign in to.</p>
        </section>
      ) : (
        <ModerationPanel apiOrigin={apiOrigin} />
      )}
    </PageShell>
  );
}
