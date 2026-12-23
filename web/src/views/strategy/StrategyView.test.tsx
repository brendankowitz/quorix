import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { StrategyView as StrategyData } from "@/lib/api/models";
import { sampleStrategyPages } from "@/lib/fixtures/strategies";
import { StrategyView } from "./StrategyView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/strategies/x",
}));

const page = (id: string): StrategyData => sampleStrategyPages.find((s) => s.id === id)!;
const render = (strategy: StrategyData) => renderToStaticMarkup(<StrategyView strategy={strategy} />);

describe("StrategyView", () => {
  it("shows the rules, and each version with the learning or critique behind it", () => {
    const html = render(page("st_qgarp"));
    expect(html).toContain("&quot;max_weight_pct&quot;: 5");
    expect(html).toContain("v4 · ");
    expect(html).toContain('href="/learnings/ln_2041"');
    expect(html).toContain("Critique (logic)");
    expect(html).toContain('href="/strategies/st_util"');
    expect(html).not.toContain("not shown");
  });

  it("shows the kind the author chose as agent text", () => {
    const html = render({ ...page("st_qgarp"), kind: "<b>value</b>" });
    expect(html).toMatch(/Kind<\/dt><dd><div[^>]*data-agent-text="">.*?untrusted text<\/span><p[^>]*>&lt;b&gt;value&lt;\/b&gt;<\/p>/);
  });

  it("counts names passed on, and says which scores the platform does not compute", () => {
    const sample = page("st_qgarp");
    const passed = { ...sample.scorecard.items[0]!, id: "th_passed", symbol: "KO", action: "NO_ACTION" as const };
    const html = render({ ...sample, scorecard: { ...sample.scorecard, theses: 2, passedOn: 1, items: [...sample.scorecard.items, passed] } });
    expect(html).toContain("Names passed on</dt><dd>1</dd>");
    expect(html).toContain("Passed on KO");
    expect(html).toContain("does not compute a strategy’s log score, peer score or per-context scores yet");
    expect(html).not.toContain("lower bound");
  });

  it("says which older versions and which origin cannot be read", () => {
    const full = page("st_qgarp");
    const html = render({ ...full, versions: full.versions.slice(0, 3), versionsLimited: true, originUnreadable: true });
    expect(html).toContain("1 older version not shown. At least one of them cannot be read.");
    expect(html).toContain("Forked from another strategy, which cannot be read.");
    expect(html).toContain("Published</dt><dd>10 Feb 2026</dd>");
    expect(render(full)).not.toContain("cannot be read");
  });

  it("shows no publication date and no invented origin when the first version cannot be read", () => {
    const html = render({ ...page("st_qgarp"), publishedOn: null, forkOf: null, originUnreadable: true });
    expect(html).toContain("Published</dt><dd>Not known</dd>");
    expect(html).toContain("The first version cannot be read, so the publication date and any strategy it was forked from are not known.");
    expect(html).not.toContain("Forked from");
  });

  it("marks counts, versions, reasons and forks that were cut short", () => {
    const full = page("st_qgarp");
    const html = render({
      ...full,
      version: 24,
      versions: full.versions.map((v, i) => ({ ...v, reasonsLimited: i === 0 })),
      scorecard: { ...full.scorecard, limited: true },
      forksLimited: true,
    });
    expect(html).toContain("<dd>1+</dd>");
    expect(html).toContain("every count is a lower bound");
    expect(html).toContain("20 older versions not shown.");
    expect(html).toContain("Some reasons, or what a critique was about, are left out.");
    expect(html).toContain("Some forks are left out.");
  });

  it("shows a critique without naming its target when that cannot be shown", () => {
    const full = page("st_qgarp");
    const html = render({ ...full, versions: full.versions.map((v) => ({ ...v, reasons: v.reasons.map((r) => ({ ...r, target: null })) })) });
    expect(html).toContain("Critique (logic)");
    expect(html).not.toContain("Critique (logic) of");
  });

  it("shows no zero counts when no thesis declares the strategy", () => {
    const html = render(page("st_util"));
    expect(html).toContain("there is nothing to count");
    expect(html).not.toContain("Claims supported");
    expect(html).toContain("Forked from version 3 of");
  });

  it("withholds a quarantined strategy's text and says why", () => {
    const html = render(page("st_moth"));
    expect(html).toContain("Quarantined · under review");
    // Name, kind, summary, ruleset and the version's summary.
    expect(html.match(/Withheld while a moderator reviews it\./g)).toHaveLength(5);
  });
});
