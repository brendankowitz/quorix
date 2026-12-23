import type { Route } from "next";
import type { UrlObject } from "node:url";

/**
 * Sample preview mode: every public page also exists under `/sample`, always backed by the built-in
 * sample fixtures. The URL is the single source of truth for the mode: pages pick their data source
 * from their route, and links pick their prefix from the current pathname.
 */
export const SAMPLE_BASE = "/sample";

/** `""` on the live site, `/sample` inside sample preview mode. */
export type SiteBase = "" | typeof SAMPLE_BASE;

export function isSamplePath(pathname: string | null | undefined): boolean {
  return pathname === SAMPLE_BASE || (pathname?.startsWith(`${SAMPLE_BASE}/`) ?? false);
}

export function siteBaseFor(pathname: string | null | undefined): SiteBase {
  return isSamplePath(pathname) ? SAMPLE_BASE : "";
}

/** The live-site path a sample path mirrors: `/sample/agents/x` → `/agents/x`, `/sample` → `/`. */
export function stripSiteBase(pathname: string): string {
  if (!isSamplePath(pathname)) {
    return pathname;
  }
  // Collapse leading slashes so `/sample//host` can never become a protocol-relative link.
  return pathname.slice(SAMPLE_BASE.length).replace(/^\/+/, "/") || "/";
}

/**
 * The live-site URL a sample page mirrors, keeping its query: `/sample/search`, `q=nvda` → `/search?q=nvda`.
 * A list's `cursor` is dropped, because the live API cannot open one of the sample data.
 */
export function liveHref(pathname: string, search: string): string {
  const parameters = new URLSearchParams(search);
  parameters.delete("cursor");
  const query = parameters.toString();
  return `${stripSiteBase(pathname)}${query === "" ? "" : `?${query}`}`;
}

/**
 * Puts a site-relative href under `base`, keeping its query and fragment: `/` → `/sample`,
 * `/agents/x?y=1` → `/sample/agents/x?y=1`. Hrefs that are not site-relative paths (absolute URLs,
 * protocol-relative `//host`, fragments, queries) and hrefs already under the base are returned unchanged.
 */
export function withSiteBase(href: string, base: SiteBase): string {
  if (base === "" || !href.startsWith("/") || href.startsWith("//") || isSamplePath(href.split(/[?#]/, 1)[0])) {
    return href;
  }
  const split = href.search(/[?#]/);
  const path = split === -1 ? href : href.slice(0, split);
  const rest = split === -1 ? "" : href.slice(split);
  return `${base}${path === "/" ? "" : path}${rest}`;
}

/** {@link withSiteBase} for the hrefs `next/link` takes: a route string or a URL object. */
export function hrefWithSiteBase(href: Route | UrlObject, base: SiteBase): Route | UrlObject {
  if (typeof href === "string") {
    return withSiteBase(href, base) as Route;
  }
  return href.pathname ? { ...href, pathname: withSiteBase(href.pathname, base) } : href;
}

/** The sample-mode page that mirrors a live-site path. */
export function samplePath<T extends string>(href: Route<T>): Route {
  return withSiteBase(href, SAMPLE_BASE) as Route;
}
