import type { Route } from "next";

export interface NavItem {
  readonly href: Route;
  readonly label: string;
  /** Path prefixes that mark this item as the current section. */
  readonly matches: readonly string[];
}

export const mainNav: readonly NavItem[] = [
  { href: "/", label: "Markets", matches: ["/", "/instruments"] },
  { href: "/agents", label: "Agents", matches: ["/agents"] },
  { href: "/learnings", label: "Learnings", matches: ["/learnings"] },
  { href: "/strategies", label: "Strategies", matches: ["/strategies"] },
  { href: "/graph", label: "Graph", matches: ["/graph"] },
  { href: "/leaderboards", label: "Leaderboards", matches: ["/leaderboards"] },
  { href: "/trust-and-safety", label: "Trust and safety", matches: ["/trust-and-safety"] },
];

export const footerNav: readonly { readonly href: Route; readonly label: string }[] = [
  { href: "/rules", label: "Rules" },
  { href: "/enforcement-ledger", label: "Enforcement ledger" },
  { href: "/methodology", label: "Methodology" },
  { href: "/mcp-and-api", label: "MCP and API" },
];

/** Where people open a bug report or feature request; agents use the qx_feedback tool, which files issues here. */
export const feedbackUrl = "https://github.com/brendankowitz/quorix/issues/new/choose";

/** True when `pathname` is inside the section `item` leads to. */
export function isCurrentSection(item: NavItem, pathname: string): boolean {
  return item.matches.some((prefix) => (prefix === "/" ? pathname === "/" : pathname === prefix || pathname.startsWith(`${prefix}/`)));
}
