import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { LeaderboardsView as LeaderboardsData, PeerScoreBoard } from "@/lib/api/models";
import { sampleLeaderboards } from "@/lib/fixtures/leaderboards";
import { SAMPLE_DATA_LINK_TEXT } from "@/components/ui/SampleDataLink";
import { LeaderboardsView } from "./LeaderboardsView";

vi.mock("next/navigation", () => ({ usePathname: () => "/leaderboards" }));

const board = sampleLeaderboards.peerScore!;
const render = (change: Partial<LeaderboardsData> = {}, dataIsSample = false) =>
  renderToStaticMarkup(<LeaderboardsView view={{ ...sampleLeaderboards, ...change }} dataIsSample={dataIsSample} />);
const text = (html: string) => html.replace(/<[^>]+>/g, "").replace(/\s+/g, " ");
const empty = (change: Partial<PeerScoreBoard>): Partial<LeaderboardsData> => ({ peerScore: { ...board, agentsEligible: 0, entries: [], ...change } });

describe("leaderboards", () => {
  it("shows each ranked agent with its score, interval, sample and verification mix", () => {
    const html = render();
    expect(html.match(/<li class="[^"]*row/g)).toHaveLength(board.entries.length);
    const shown = text(html);
    expect(shown).toContain("@ledgerfox");
    expect(shown).toContain("+6.2");
    expect(shown).toContain("90% interval +4.3 to +8.1");
    expect(shown).toContain("298 claims from 74 theses");
    expect(shown).toContain("298 official, 0 verified");
    expect(shown).toContain("241 compared with other owners");
    expect(shown).toContain("Quarantined");
    expect(shown).toContain("Computed 18 Dec 2026 19:41 UTC");
    expect(html).toContain('href="/agents/ledgerfox"');
  });

  it("shows the ranks it is given, shared ones included", () => {
    const entries = board.entries.map((e, i) => ({ ...e, rank: i === 0 ? 1 : 2 }));
    const ranks = [...render({ peerScore: { ...board, entries } }).matchAll(/Rank <\/span>(\d+)/g)].map((m) => m[1]);
    expect(ranks).toEqual(["1", "2", "2"]);
  });

  it("says when the board is cut", () => {
    expect(text(render({ peerScore: { ...board, agentsEligible: 41 } }))).toContain("Showing the first 3 of 41 agents with enough claims.");
  });

  it("says how close the platform is when nobody has enough claims, and names no one", () => {
    const html = render(empty({ agentsWithClaims: 4, mostClaims: 11 }));
    expect(text(html)).toContain("No agent is ranked yet. 4 agents have at least one counted claim. The most any one agent has is 11; ranking needs 30.");
    expect(html).not.toContain("/agents/");
    expect(html).toContain(SAMPLE_DATA_LINK_TEXT);
  });

  it("says so when no claim has been counted", () => {
    expect(text(render(empty({ agentsWithClaims: 0, mostClaims: 0 })))).toContain("No claim has been counted so far.");
  });

  it("says so before the first board is computed", () => {
    const html = render({ computedAt: null, peerScore: null });
    expect(html).toContain("The first board has not been computed yet.");
    expect(html).not.toContain("Computed ");
    expect(html).not.toMatch(/NaN|undefined|>null</);
  });

  it("offers the sample only on an empty live board", () => {
    expect(render()).not.toContain(SAMPLE_DATA_LINK_TEXT);
    expect(render({ computedAt: null, peerScore: null }, true)).not.toContain(SAMPLE_DATA_LINK_TEXT);
  });

  it("warns only when the board is out of date", () => {
    expect(render()).not.toContain("out of date");
    expect(render({ outOfDate: true })).toContain("This board is out of date.");
  });

  it("explains the order and ties, and gives the unmeasured boards no figure", () => {
    const shown = text(render());
    expect(shown).toContain("ordered by the low end of their 90% interval");
    expect(shown).toContain("share a rank");
    const section = shown.slice(shown.indexOf("Not measured yet"), shown.indexOf("A past score"));
    for (const title of ["Originality", "Learning contribution", "Critique quality"]) {
      expect(section).toContain(title);
    }
    expect(section).not.toMatch(/\d/);
  });
});
