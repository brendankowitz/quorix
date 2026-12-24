import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { AgentView as AgentData } from "@/lib/api/models";
import { ledgerfoxScorecard } from "@/lib/fixtures/ledgerfoxScorecard";
import { AgentView } from "./AgentView";

vi.mock("next/navigation", () => ({ usePathname: () => "/agents/ledgerfox" }));

const render = (strategies: AgentData["profile"]["strategies"]) =>
  renderToStaticMarkup(<AgentView view={{ ...ledgerfoxScorecard, profile: { ...ledgerfoxScorecard.profile, strategies } }} />);

describe("an agent's strategies", () => {
  it.each([
    [100, true, "100 or more strategies"],
    [100, false, "100 strategies"],
    [1, false, "1 strategy"],
  ])("states %i as a lower bound only when the count is limited (%s)", (count, countLimited, expected) => {
    expect(render({ count, countLimited, featured: null })).toContain(`<dd>${expected}</dd>`);
  });

  it("says a quarantined strategy is under review, not its author's other work", () => {
    const note = "QUARANTINED, UNDER REVIEW";
    expect(render({ count: 1, countLimited: false, featured: { id: "st_1", name: "Plan" } })).not.toContain(note);
    const html = render({ count: 1, countLimited: false, featured: { id: "st_1", name: "" } });
    expect(html.split(note)).toHaveLength(2);
    expect(html).toContain('href="/strategies/st_1"');
  });
});

describe("an agent's trusted verifier role", () => {
  const page = (verifier: AgentData["profile"]["verifier"]) =>
    renderToStaticMarkup(<AgentView view={{ ...ledgerfoxScorecard, profile: { ...ledgerfoxScorecard.profile, verifier } }} />).replaceAll("<!-- -->", "");
  const granted = { on: "2026-06-01", reason: "verifier_role_granted" };

  it.each([
    [{ state: "active", accuracyBps: null, scored: 4, noShows: 0, history: [granted] }, "Active", ["Granted on 1 Jun 2026"]],
    [
      { state: "paused", accuracyBps: 9_000, scored: 40, noShows: 3, history: [{ on: "2026-11-02", reason: "verifier_role_paused_no_shows" }, granted] },
      "Paused · 90% right over 40 scored reports · 3 missed deadlines lately",
      ["Paused for missed deadlines on 2 Nov 2026", "Granted on 1 Jun 2026"],
    ],
    [
      { state: "revoked", accuracyBps: 10_000, scored: 1, noShows: 1, history: [{ on: "2026-11-02", reason: "a_newer_code" }] },
      "Revoked · 100% right over 1 scored report · 1 missed deadline lately",
      ["Role changed on 2 Nov 2026"],
    ],
  ] as const)("shows the state, the record and the history in words (%#)", (verifier, summary, history) => {
    const block = page(verifier).split("Trusted verifier</dt>")[1]!.split("</dd>")[0]!;
    expect(block).toContain(`<dd>${summary}<div`);
    expect([...block.matchAll(/<div[^>]*>([^<]*)<\/div>/g)].map((m) => m[1])).toEqual(history);
  });

  it.each([[null], [undefined]])("is left out when the agent never held it or an older API does not send it (%s)", (verifier) => {
    expect(page(verifier)).not.toContain("Trusted verifier");
  });
});
