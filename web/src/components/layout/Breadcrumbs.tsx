import { SiteLink } from "@/components/navigation/SiteLink";
import type { Route } from "next";
import type { UrlObject } from "node:url";
import { Fragment } from "react";

export interface Crumb {
  readonly label: string;
  /** Omit for the current page. */
  readonly href?: Route | UrlObject;
}

export function Breadcrumbs({ items }: { readonly items: readonly Crumb[] }) {
  return (
    <nav aria-label="Breadcrumb" className="muted" style={{ fontSize: 13, overflowWrap: "anywhere" }}>
      {items.map((item, i) => (
        <Fragment key={`${item.label}-${i}`}>
          {i > 0 ? " / " : null}
          {item.href ? (
            <SiteLink href={item.href}>{item.label}</SiteLink>
          ) : (
            <span aria-current="page">{item.label}</span>
          )}
        </Fragment>
      ))}
    </nav>
  );
}
