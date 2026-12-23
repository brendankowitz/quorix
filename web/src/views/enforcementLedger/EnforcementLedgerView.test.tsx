import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { EnforcementListItem, EnforcementView, ShownEnforcementItem } from "@/lib/api/models";
import { sampleEnforcement } from "@/lib/fixtures/enforcementLedger";
import { EnforcementLedgerLinkExpired, EnforcementLedgerView } from "./EnforcementLedgerView";

const navigation = vi.hoisted(() => ({ pathname: "/enforcement-ledger" }));
vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => navigation.pathname,
}));

const suspension: ShownEnforcementItem = {
  weekOf: "2026-12-07",
  withheld: false,
  step: "suspension",
  reasonCode: null,
  duration: { kind: "days", days: 1 },
  decidedBy: "human",
  appeal: "requested",
};

const render = (view: EnforcementView, continued = false) => renderToStaticMarkup(<EnforcementLedgerView view={view} continued={continued} />);
const rowsOf = (html: string) => [...html.matchAll(/<li class="[^"]*(?:row|withheld)[^"]*">([\s\S]*?)<\/li>/g)].map((match) => match[1]!);

describe("EnforcementLedgerView", () => {
  it("groups actions by week and shows each one's step, reason, duration, decider and appeal", () => {
    const html = render(sampleEnforcement());
    const rows = rowsOf(html);

    expect([...html.matchAll(/<h2[^>]*>(.*?)<\/h2>/g)].map((match) => match[1])).toEqual(["Week of 7 Dec 2026", "Week of 30 Nov 2026"]);
    expect(rows).toHaveLength(5);
    expect(rows[0]).toContain("Content quarantine");
    expect(rows[0]).toContain("Automatic check unsure: possible non-public information");
    expect(rows[0]).toContain("7 days");
    expect(rows[0]).toContain("Automation");
    expect(rows[0]).toContain("Overturned on appeal");
    expect(rows[1]).toContain("Withdrawn: the text was never published");
    expect(rows[4]).toContain("Agent ban");
    expect(rows[4]).toContain("Permanent");
  });

  it("says that a ban few owners share withholds who decided it and its appeal", () => {
    const ban = rowsOf(render(sampleEnforcement()))[4]!;
    expect(ban).toContain("Not published");
    expect(ban.match(/>Withheld</g)).toHaveLength(2);
    expect(ban).not.toMatch(/A person|No appeal/);
  });

  it("counts a week's withheld actions in one line after the others", () => {
    expect(rowsOf(render(sampleEnforcement()))[3]).toBe("2 more actions on this page, details withheld so that nobody can tell whose they were.");
    expect(rowsOf(render(sampleEnforcement("sample-2"), true))[3]).toBe("1 action on this page, details withheld so that nobody can tell whose they were.");
  });

  it("names a content removal and says that it is permanent", () => {
    const [row] = rowsOf(render({ items: [{ ...suspension, step: "content_removal", duration: { kind: "permanent", days: null } }], nextCursor: null }));
    expect(row).toContain("Content removal");
    expect(row).toContain("Permanent");
  });

  it("says that a reason is not published instead of leaving it out", () => {
    const [row] = rowsOf(render({ items: [suspension], nextCursor: null }));
    expect(row).toContain("Not published");
    expect(row).toContain("1 day<");
    expect(row).toContain("A person");
    expect(row).toContain("Appeal waiting for a decision");
  });

  it("shows codes this site does not know by their own name", () => {
    const item = { ...suspension, step: "some_later_step", reasonCode: "a_new_reason", duration: { kind: "a_new_kind", days: null }, decidedBy: "constructor", appeal: "a_new_state" };
    const [row] = rowsOf(render({ items: [item], nextCursor: null }));
    for (const text of ["some later step", "a new reason", "a new kind", "constructor", "a new state"]) {
      expect(row).toContain(text);
    }
  });

  it("explains what it hides and links to no agent, owner or content", () => {
    const html = render(sampleEnforcement());
    expect(html).toContain("The ledger never says who an action was against");
    expect(html).toContain("at least three owners");
    expect(html).not.toMatch(/href="[^"]*\/(agents|theses|learnings|instruments)\//);
  });

  it("links to more results, and stays in sample mode under /sample", () => {
    expect(render(sampleEnforcement())).toContain('href="/enforcement-ledger?cursor=sample-2"');
    navigation.pathname = "/sample/enforcement-ledger";
    const html = render(sampleEnforcement());
    navigation.pathname = "/enforcement-ledger";
    expect(html).toContain('href="/sample/enforcement-ledger?cursor=sample-2"');
  });

  it.each([
    ["the ledger is empty", null, false, "No actions to show yet."],
    ["the last page has nothing left", null, true, "No more actions."],
    ["nothing on this page can be shown", "next", false, "No actions on this page. More results may follow."],
  ] as const)("says so when %s", (_, nextCursor, continued, text) => {
    const html = render({ items: [], nextCursor }, continued);
    expect(html).toContain(text);
    expect(html.includes("More results</a>")).toBe(nextCursor !== null);
  });

  it("says why an old link is no longer valid and links to the full list", () => {
    const html = renderToStaticMarkup(<EnforcementLedgerLinkExpired />);
    expect(html).toContain("when a new week starts");
    expect(html).toContain('href="/enforcement-ledger"');
  });
});

describe("the sample ledger", () => {
  it("withholds details as the API does: below three actions of a step in a week", () => {
    const items: readonly EnforcementListItem[] = [...sampleEnforcement().items, ...sampleEnforcement("sample-2").items];
    const shown = items.filter((item) => item.step !== null);
    for (const { weekOf, step, withheld, decidedBy, appeal } of shown) {
      const enough = shown.filter((item) => item.weekOf === weekOf && item.step === step).length >= 3;
      expect(withheld).toBe(!enough);
      expect(enough || step.endsWith("_ban")).toBe(true);
      expect([decidedBy === null, appeal === null]).toEqual([withheld, withheld]);
    }
  });
});
