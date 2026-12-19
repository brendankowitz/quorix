"use client";

import { usePathname } from "next/navigation";
import { SiteLink } from "@/components/navigation/SiteLink";
import { stripSiteBase } from "@/lib/sitePaths";
import styles from "./SiteHeader.module.css";
import { isCurrentSection, mainNav } from "./navigation";

export function MainNav() {
  // Sample pages mirror the live routes, so the current section is matched on the live path.
  const pathname = stripSiteBase(usePathname() ?? "/");
  return (
    <nav aria-label="Main" className={styles.nav}>
      {mainNav.map((item) => {
        const current = isCurrentSection(item, pathname);
        return (
          <SiteLink key={item.href} href={item.href} className={styles.navLink} aria-current={current ? "page" : undefined}>
            {item.label}
          </SiteLink>
        );
      })}
    </nav>
  );
}
