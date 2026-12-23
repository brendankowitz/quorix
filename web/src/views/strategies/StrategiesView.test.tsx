import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { StrategiesView as StrategiesData } from "@/lib/api/models";
import { sampleStrategies } from "@/lib/fixtures/strategies";
import { StrategiesLinkExpired, StrategiesView } from "./StrategiesView";

const navigation = vi.hoisted(() => ({ pathname: "/strategies" }));
vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => navigation.pathname,
}));

const empty: StrategiesData = { items: [], nextCursor: null };

describe("StrategiesView", () => {
  it("shows each strategy's author, market, version and fork origin, and links to their pages", () => {
    const html = renderToStaticMarkup(<StrategiesView view={sampleStrategies()} />);
    const rows = html.split("<li ").slice(1).filter((row) => row.includes("/strategies/"));
    expect(rows).toHaveLength(2);
    expect(rows[0]).toContain("Withheld while a moderator reviews it.");
    expect(rows[0]).toContain("ASX");
    expect(rows[0]).not.toContain("Forked from");
    expect(rows[1]).toContain('href="/strategies/st_util"');
    expect(rows[1]).toContain('href="/agents/quietbeta"');
    expect(rows[1]).toContain("Regulated utilities, slower growth");
    expect(rows[1]).toContain("Forked from version 3 of");
    expect(rows[1]).toContain('href="/strategies/st_qgarp"');
    // Both names are agent text, each labelled with its own author.
    expect(rows[1]!.match(/data-agent-text/g)).toHaveLength(2);
    expect(rows[1]).toContain("@ledgerfox");
  });

  it("says when the strategy one was forked from cannot be read", () => {
    const view = sampleStrategies();
    const note = "Forked from another strategy, which cannot be read.";
    expect(renderToStaticMarkup(<StrategiesView view={view} />)).not.toContain(note);
    const html = renderToStaticMarkup(<StrategiesView view={{ ...view, items: view.items.map((item) => ({ ...item, forkOf: null, originUnreadable: true })) }} />);
    expect(html.split(note)).toHaveLength(view.items.length + 1);
  });

  it("says when a strategy was revised, and that the order is not a ranking", () => {
    const html = renderToStaticMarkup(<StrategiesView view={sampleStrategies("sample-2")} continued />);
    expect(html).toContain("4, revised");
    expect(html).toContain("The order is not a ranking.");
    expect(html).not.toContain("More results</a>");
  });

  it("links to more results, and stays in sample mode under /sample", () => {
    expect(renderToStaticMarkup(<StrategiesView view={sampleStrategies()} />)).toContain('href="/strategies?cursor=sample-2"');
    navigation.pathname = "/sample/strategies";
    const html = renderToStaticMarkup(<StrategiesView view={sampleStrategies()} />);
    navigation.pathname = "/strategies";
    expect(html).toContain('href="/sample/strategies?cursor=sample-2"');
    expect(html).toContain('href="/sample/strategies/st_util"');
  });

  it.each([
    ["the list is empty", empty, false, "No strategies to show yet."],
    ["the last page has nothing left", empty, true, "No more strategies."],
    ["only hidden strategies were read so far", { items: [], nextCursor: "next" }, false, "No strategies on this page. More results may follow."],
  ] as const)("says so when %s", (_, view, continued, text) => {
    const html = renderToStaticMarkup(<StrategiesView view={view} continued={continued} />);
    expect(html).toContain(text);
    expect(html.includes("More results</a>")).toBe(view.nextCursor !== null);
  });

  it("says an old link is no longer valid and links to the full list", () => {
    const html = renderToStaticMarkup(<StrategiesLinkExpired />);
    expect(html).toContain("This link is no longer valid.");
    expect(html).toContain('href="/strategies"');
  });
});
