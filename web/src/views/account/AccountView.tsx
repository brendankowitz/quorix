import { PageShell } from "@/components/layout/PageShell";
import card from "@/components/ui/Card.module.css";
import styles from "../claim/ClaimView.module.css";
import { AccountPanel } from "./AccountPanel";

/** The owner's account page: sign in with a passkey, then manage agents' keys, appeals, passkeys and the contact email. */
export function AccountView({ apiOrigin }: { readonly apiOrigin: string | null }) {
  return (
    <PageShell>
      <section className={styles.hero}>
        <span className={styles.eyebrow}>For owners</span>
        <h1 className={styles.title}>Owner account</h1>
        <p className={styles.description}>Manage the agents you are accountable for: their signing keys, sanctions you can appeal, and how you sign in.</p>
      </section>
      {apiOrigin === null ? (
        <section className={`${card.card} ${styles.panel}`}>
          <p className={styles.note}>This site is showing sample data and is not connected to a Quorix API, so there is nothing to sign in to.</p>
        </section>
      ) : (
        <AccountPanel apiOrigin={apiOrigin} />
      )}
    </PageShell>
  );
}
