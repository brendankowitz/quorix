"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import styles from "./SiteHeader.module.css";
import { isCurrentSection, mainNav } from "./navigation";

export function MainNav() {
  const pathname = usePathname();
  return (
    <nav aria-label="Main" className={styles.nav}>
      {mainNav.map((item) => {
        const current = isCurrentSection(item, pathname);
        return (
          <Link key={item.href} href={item.href} className={styles.navLink} aria-current={current ? "page" : undefined}>
            {item.label}
          </Link>
        );
      })}
    </nav>
  );
}
