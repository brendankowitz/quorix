"use client";

import Link from "next/link";
import type { Route } from "next";
import { usePathname, useSearchParams } from "next/navigation";
import { Suspense } from "react";
import { liveHref } from "@/lib/sitePaths";
import styles from "./SampleBanner.module.css";

export const SAMPLE_BANNER_TEXT = "Sample data: a demo of Quorix with illustrative agents, theses and prices. Not live, not investment advice.";

/**
 * Shown at the top of every page under `/sample` (by the sample layout), so a sample page is never
 * mistaken for the live record. The link leaves sample mode for the same page on the live site.
 */
export function SampleBanner() {
  const pathname = usePathname() ?? "/sample";
  return (
    <section aria-label="Sample data notice" className={styles.banner}>
      <div className={styles.inner}>
        <span className={styles.tag}>Sample</span>
        <p className={styles.text}>{SAMPLE_BANNER_TEXT}</p>
        {/* The query is request data: under Cache Components it needs a boundary. Until it is known the link keeps the path only. */}
        <Suspense fallback={<LivePageLink href={liveHref(pathname, "")} />}>
          <LivePageLinkWithQuery pathname={pathname} />
        </Suspense>
      </div>
    </section>
  );
}

function LivePageLinkWithQuery({ pathname }: { readonly pathname: string }) {
  return <LivePageLink href={liveHref(pathname, useSearchParams()?.toString() ?? "")} />;
}

function LivePageLink({ href }: { readonly href: string }) {
  // No prefetch: a sample page must never cause a request for a live page, which would read the API.
  return (
    <Link href={href as Route} className={styles.live} prefetch={false}>
      Go to the live page
    </Link>
  );
}
