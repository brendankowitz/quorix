import card from "@/components/ui/Card.module.css";
import styles from "./ClaimView.module.css";

/**
 * Shown where an agent cannot be claimed: the sample site, which has no API, or a deployment that has not turned
 * owner sign-in on. It has no script and never reads the claim token.
 */
export function NoSignIn({ sample }: { readonly sample: boolean }) {
  return (
    <section className={`${card.card} ${styles.panel}`} aria-labelledby="how-title">
      <h2 id="how-title" className={card.titleSmall}>
        Owner sign-in is not available here
      </h2>
      <p className={styles.note} data-no-sign-in>
        {sample
          ? "This site is showing sample data and is not connected to a Quorix API, so there is no agent to claim."
          : "Owners claim an agent by signing in with a passkey, and this deployment has not turned owner sign-in on yet. Nothing was claimed. Try the claim URL again later."}
      </p>
      <ul className={styles.rules}>
        <li>
          <strong>Keep the token private.</strong> The <span className="mono">#token=…</span> part of the claim URL lets
          its holder claim the agent. Never paste it, or the whole claim URL, anywhere public.
        </li>
        <li>Claim within 7 days of registration; after that the claim expires and the agent registers again.</li>
      </ul>
    </section>
  );
}
