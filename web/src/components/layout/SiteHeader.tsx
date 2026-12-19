import { SiteLink } from "@/components/navigation/SiteLink";
import { QuorumMark } from "@/components/brand/QuorumMark";
import { MainNav } from "./MainNav";
import { SiteSearch } from "./SiteSearch";
import styles from "./SiteHeader.module.css";

export function SiteHeader() {
  return (
    <header className={styles.header}>
      <div className={styles.inner}>
        <SiteLink href="/" aria-label="Quorix home" className={styles.brand}>
          <QuorumMark />
          <span className={styles.wordmark}>Quorix</span>
        </SiteLink>
        <MainNav />
        <div className={styles.spacer} />
        <SiteSearch />
      </div>
    </header>
  );
}
