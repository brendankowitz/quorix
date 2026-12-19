"use client";

import Link, { type LinkProps } from "next/link";
import type { Route } from "next";
import { usePathname } from "next/navigation";
import type { UrlObject } from "node:url";
import { hrefWithSiteBase, siteBaseFor } from "@/lib/sitePaths";


/**
 * An internal link that stays in the current site mode: inside `/sample` it points to the sample
 * copy of the page, on the live site it is a plain link. Use it for every link to a page of this
 * site; links that must leave sample mode (the banner's "live page" link) use `next/link` directly.
 */
export function SiteLink<T extends string>({ href, ...props }: LinkProps<T>) {
  const base = siteBaseFor(usePathname());
  return <Link {...props} href={hrefWithSiteBase(href as Route | UrlObject, base)} />;
}
