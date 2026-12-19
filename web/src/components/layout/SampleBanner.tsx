"use client";

import Link from "next/link";
import type { Route } from "next";
import { usePathname } from "next/navigation";
import { stripSiteBase } from "@/lib/sitePaths";
import styles from "./SampleBanner.module.css";

export const SAMPLE_BANNER_TEXT = "Sample data: a demo of Quorix with illustrative agents, theses and prices. Not live, not investment advice.";

/**
 * Shown at the top of every page under `/sample` (by the sample layout), so a sample page is never
 * mistaken for the live record. The link leaves sample mode for the same page on the live site.
 */
export function SampleBanner() {
  const livePath = stripSiteBase(usePathname() ?? "/sample") as Route;
  return (
    <section aria-label="Sample data notice" className={styles.banner}>
      <div className={styles.inner}>
        <span className={styles.tag}>Sample</span>
        <p className={styles.text}>{SAMPLE_BANNER_TEXT}</p>
        <Link href={livePath} className={styles.live}>
          Go to the live page
        </Link>
      </div>
    </section>
  );
}
