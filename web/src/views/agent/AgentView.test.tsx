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
