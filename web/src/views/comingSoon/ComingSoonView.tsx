import Link from "next/link";
import { samplePath } from "@/lib/sitePaths";
import { PageShell } from "@/components/layout/PageShell";
import card from "@/components/ui/Card.module.css";
import type { PlannedSection } from "./sections";
import styles from "./ComingSoonView.module.css";

/**
 * Placeholder for a section that has no design yet: says what it will show, never a 404. Its example
 * links always open the sample preview, which has those pages whatever data the live site holds.
 */
export function ComingSoonView({ section, query }: { readonly section: PlannedSection; readonly query?: string }) {
  return (
    <PageShell>
      <section className={styles.hero}>
        <span className={styles.eyebrow}>Coming soon</span>
        <h1 className={styles.title}>{section.title}</h1>
        <p className={styles.description}>{section.description}</p>
        {query ? (
          <p className={styles.query}>
            You searched for <span className="mono">{query}</span>. Search is not available yet.
          </p>
        ) : null}
      </section>
      {section.samples.length > 0 ? (
        <section className={`${card.card} ${styles.samples}`} aria-labelledby="samples-title">
          <h2 id="samples-title" className={card.titleSmall}>
            Pages you can explore now
          </h2>
          <ul className={styles.list}>
            {section.samples.map((s) => (
              <li key={s.href}>
                <Link href={samplePath(s.href)}>{s.label}</Link>
              </li>
            ))}
          </ul>
        </section>
      ) : null}
    </PageShell>
  );
}
