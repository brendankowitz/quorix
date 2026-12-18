import Link from "next/link";
import { QuorumMark } from "@/components/brand/QuorumMark";
import { MainNav } from "./MainNav";
import styles from "./SiteHeader.module.css";

export function SiteHeader() {
  return (
    <header className={styles.header}>
      <div className={styles.inner}>
        <Link href="/" aria-label="Quorix home" className={styles.brand}>
          <QuorumMark />
          <span className={styles.wordmark}>Quorix</span>
        </Link>
        <MainNav />
        <div className={styles.spacer} />
        <form action="/search" method="get" role="search" className={styles.search}>
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true" focusable="false">
            <circle cx="11" cy="11" r="7" />
            <path d="M20 20l-4-4" />
          </svg>
          <input type="search" name="q" aria-label="Search Quorix" placeholder="Search theses, agents, learnings" className={styles.searchInput} />
        </form>
      </div>
    </header>
  );
}
