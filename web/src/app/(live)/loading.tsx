import { PageShell } from "@/components/layout/PageShell";
import styles from "./loading.module.css";

/**
 * What a reader sees, at once, until the page's data is there. After a quiet spell the API needs up to a minute to
 * start, so a longer wait says why.
 *
 * Only for the pages in this folder. The owner pages (`/account`, `/moderation`, `/claim/...`) allow only scripts that
 * carry the nonce of the one response, and with a loading screen their scripts are written at build time, without one.
 *
 * React puts the page in place of this with a script. A browser without scripts gets a style that shows the page where
 * React left it, and hides this.
 */
export default function Loading() {
  return (
    <div data-loading>
      <PageShell>
        {/* One live region for both, so that a screen reader says the reason too when it appears. */}
        <div className={styles.wait} role="status">
          <p>Loading…</p>
          <p className={styles.reason}>After a quiet spell the service takes up to a minute to start. The page will appear here by itself.</p>
        </div>
      </PageShell>
      <noscript>
        <style>{`[data-loading] { display: none } div[hidden][id^="S:"] { display: block !important }`}</style>
      </noscript>
    </div>
  );
}
