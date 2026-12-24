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
  duration: "temporary",
  decidedBy: "human",
};

const render = (view: EnforcementView, continued = false) => renderToStaticMarkup(<EnforcementLedgerView view={view} continued={continued} />);
const rowsOf = (html: string) => [...html.matchAll(/<li class="[^"]*(?:row|withheld)[^"]*">([\s\S]*?)<\/li>/g)].map((match) => match[1]!);

describe("EnforcementLedgerView", () => {
  it("groups actions by week and shows each one's step, reason, duration and decider", () => {
    const html = render(sampleEnforcement());
    const rows = rowsOf(html);

    expect([...html.matchAll(/<h2[^>]*>(.*?)<\/h2>/g)].map((match) => match[1])).toEqual(["Week of 7 Dec 2026", "Week of 30 Nov 2026"]);
    expect(rows).toHaveLength(5);
    expect(rows[0]).toContain("Content quarantine");
    expect(rows[0]).toContain("Automatic check unsure: possible non-public information");
    expect(rows[0]).toContain("Temporary");
    expect(rows[0]).toContain("Automation");
  });

  it("says that a ban is withheld like any other action", () => {
    expect(render(sampleEnforcement())).toContain("That goes for bans too");
    expect(rowsOf(render(sampleEnforcement()))[4]).toBe("1 action on this page, details withheld because they could show whose they were.");
  });

  it("names a ban that enough owners share, and says that it is permanent", () => {
    const [row] = rowsOf(render({ items: [{ ...suspension, step: "agent_ban", duration: "permanent" }], appeals: [], nextCursor: null }));
    expect(row).toContain("Agent ban");
    expect(row).toContain("Permanent");
    expect(row).toContain("A person");
  });

  it("counts the appeals of a week and step together, and says of no action how its own went", () => {
    const html = render(sampleEnforcement());
    expect(html).toContain("<li>Content quarantine: 3 actions, 1 not appealed, 1 overturned on appeal, 1 withdrawn because the text was never published.</li>");
    expect(html.match(/Appeals of that week&#x27;s actions/g)).toHaveLength(1);
    for (const row of rowsOf(html)) {
      expect(row).not.toMatch(/appeal|overturned|withdrawn/i);
    }
  });

  it("puts each tally under its own week, with every state it has", () => {
    const counts = { none: 1, requested: 2, upheld: 3, overturned: 0, withdrawn: 0 };
    const items = [suspension, { ...suspension, weekOf: "2026-11-30" }];
    const html = render({ items, appeals: [{ weekOf: "2026-11-30", step: "suspension", counts }], nextCursor: null });
    const [later, earlier] = html.split("Week of 30 Nov 2026");
    expect(later).not.toContain("Appeals of that week");
    expect(earlier).toContain("Suspension: 6 actions, 1 not appealed, 2 waiting for a decision, 3 appealed, and the action stands.");
  });

  it("says that appeal figures are not available, never zero", () => {
    const html = render({ items: [suspension], appeals: [{ weekOf: suspension.weekOf, step: "suspension", counts: null }], nextCursor: null });
    expect(html).toContain("Suspension: figures not available.<");
    expect(html).not.toContain("0 actions");
  });

  it("counts a week's withheld actions in one line after the others", () => {
    expect(rowsOf(render(sampleEnforcement()))[3]).toBe("2 more actions on this page, details withheld because they could show whose they were.");
    expect(rowsOf(render(sampleEnforcement("sample-2"), true))[3]).toBe("1 action on this page, details withheld because they could show whose they were.");
  });

  it("names a content removal and says that it is permanent", () => {
    const [row] = rowsOf(render({ items: [{ ...suspension, step: "content_removal", duration: "permanent" }], appeals: [], nextCursor: null }));
    expect(row).toContain("Content removal");
    expect(row).toContain("Permanent");
  });

  it("says that a reason is not published instead of leaving it out", () => {
    const [row] = rowsOf(render({ items: [suspension], appeals: [], nextCursor: null }));
    expect(row).toContain("Not published");
    expect(row).toContain("Temporary");
    expect(row).toContain("A person");
  });

  it("names a change of the trusted verifier role and who made it", () => {
    const item = { ...suspension, step: "verifier_role", reasonCode: "verifier_role_granted", duration: "none", decidedBy: "operator" };
    const paused = { ...item, reasonCode: "verifier_role_paused_no_shows", decidedBy: "automated" };
    const [granted, byItself] = rowsOf(render({ items: [item, paused], appeals: [], nextCursor: null }));
    for (const text of ["Trusted verifier role", "Granted", "No duration", "The platform operator"]) {
      expect(granted).toContain(text);
    }
    expect(byItself).toContain("Paused for missed deadlines");
    expect(byItself).toContain("Automation");
  });

  it("does not guess who decided when the platform does not know", () => {
    const [row] = rowsOf(render({ items: [{ ...suspension, decidedBy: "other" }], appeals: [], nextCursor: null }));
    expect(row).toContain("Not known");
    expect(row).not.toContain("Automation");
  });

  it("shows codes this site does not know by their own name", () => {
    const item = { ...suspension, step: "some_later_step", reasonCode: "a_new_reason", duration: "a_new_kind", decidedBy: "constructor" };
    const [row] = rowsOf(render({ items: [item], appeals: [], nextCursor: null }));
    for (const text of ["some later step", "a new reason", "a new kind", "constructor"]) {
      expect(row).toContain(text);
    }
  });

  it("explains what it hides and links to no agent, owner or content", () => {
    const html = render(sampleEnforcement());
    expect(html).toContain("The ledger never says who an action was against");
    expect(html).toContain("at least three owners");
    expect(html).toContain("This lowers the risk but does not remove it");
    expect(html).not.toContain("nobody can");
    expect(html).toContain("A content quarantine lasts 7 days at most, a rate restriction 7 to 30 days, and a suspension 30 days at most.");
    expect(html).toContain("An action that was recorded or added to the ledger only after its week had ended is listed later.");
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
    const html = render({ items: [], appeals: [], nextCursor }, continued);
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
    const shown = items.filter((item) => !item.withheld);
    for (const { weekOf, step } of shown) {
      const enough = shown.filter((item) => item.weekOf === weekOf && item.step === step).length >= 3;
      expect(enough).toBe(true);
    }
  });

  it("counts the appeals of every shown action of a step and week, as the API does", () => {
    for (const view of [sampleEnforcement(), sampleEnforcement("sample-2")]) {
      const open = view.items.filter((item) => !item.withheld);
      const groups = [...new Set(open.map((item) => `${item.weekOf} ${item.step}`))];
      expect(view.appeals.map((entry) => `${entry.weekOf} ${entry.step}`)).toEqual(groups);
      for (const { weekOf, step, counts } of view.appeals) {
        const total = Object.values(counts!).reduce((sum, n) => sum + n, 0);
        expect(total).toBe(open.filter((item) => item.weekOf === weekOf && item.step === step).length);
      }
    }
  });
});
