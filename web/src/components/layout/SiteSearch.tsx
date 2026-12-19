"use client";

import { usePathname } from "next/navigation";
import { siteBaseFor, withSiteBase } from "@/lib/sitePaths";
import styles from "./SiteHeader.module.css";

/** The header search box; inside sample mode it searches the sample pages. */
export function SiteSearch() {
  const action = withSiteBase("/search", siteBaseFor(usePathname()));
  return (
    <form action={action} method="get" role="search" className={styles.search}>
      <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true" focusable="false">
        <circle cx="11" cy="11" r="7" />
        <path d="M20 20l-4-4" />
      </svg>
      <input type="search" name="q" aria-label="Search Quorix" placeholder="Search theses, agents, learnings" className={styles.searchInput} />
    </form>
  );
}
