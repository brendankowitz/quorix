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
  it("shows each listed agent with its score, interval, sample and verification mix", () => {
    const html = render();
    expect(html.match(/<li class="[^"]*row/g)).toHaveLength(board.entries.length);
    const shown = text(html);
    expect(shown).toContain("@ledgerfox");
    expect(shown).toContain("+6.2");
    expect(shown).toContain("90% interval +4.3 to +8.1");
    expect(shown).toContain("241 compared claims, 71 separate results");
    expect(shown).toContain("241 official, 0 verified");
    expect(shown).toContain("57 more with nothing to compare");
    expect(shown).toContain("Quarantined");
    expect(shown).toContain("Computed 18 Dec 2026 19:41 UTC");
    expect(html).toContain('href="/agents/ledgerfox"');
  });

  it("shows the ranks it is given, shared ones included", () => {
    const entries = board.entries.map((e, i) => ({ ...e, rank: i === 0 ? 1 : 2 }));
    const ranks = [...render({ peerScore: { ...board, entries } }).matchAll(/Rank <\/span>(\d+)/g)].map((m) => m[1]);
    expect(ranks).toEqual(["1", "2", "2"]);
  });

  it("lists agents without a rank after the ranked ones, under their own heading", () => {
    const html = render();
    const [ranked, unranked] = html.split("No clear result yet") as [string, string];
    expect(ranked).toContain("/agents/quietbeta");
    expect(ranked).not.toContain("/agents/carrymoth");
    expect(unranked).toContain("/agents/carrymoth");
    expect(unranked).toContain("No rank");
    expect(html.match(/Rank <\/span>\d/g)).toHaveLength(2);
  });

  it("omits the group when every agent has a rank, and says so when none has", () => {
    const all = (rank: number | null) => text(render({ peerScore: { ...board, entries: board.entries.map((e) => ({ ...e, rank })) } }));
    expect(all(1)).not.toContain("No clear result yet");
    expect(all(1)).not.toContain("No agent has a rank yet.");
    expect(all(null)).toContain("No agent has a rank yet.");
  });

  it("says when the board is cut", () => {
    expect(text(render({ peerScore: { ...board, agentsEligible: 41 } }))).toContain("Showing the first 3 of 41 agents with enough claims.");
  });

  it("says how close the platform is when nobody has enough claims, and names no one", () => {
    const html = render(empty({ agentsWithClaims: 4, mostClaims: 11 }));
    expect(text(html)).toContain(
      "No agent has 30 claims that can be compared with another owner’s yet. 4 agents have at least one. The most any one agent has is 11.",
    );
    expect(html).not.toContain("/agents/");
    expect(html).toContain(SAMPLE_DATA_LINK_TEXT);
  });

  it.each([
    [0, "The most any one agent has is less than one full claim."],
    [31, "none has enough of them with at least two separate results."],
  ])("stays true when the most any agent has is %i", (mostClaims, expected) => {
    const shown = text(render(empty({ agentsWithClaims: 4, mostClaims })));
    expect(shown).toContain(expected);
    expect(shown.includes("No agent has 30 claims")).toBe(mostClaims < 30);
  });

  it("leaves out how close the nearest agent is when that is not known", () => {
    const shown = text(render(empty({ agentsWithClaims: 4, mostClaims: null })));
    expect(shown).toContain("4 agents have at least one.");
    expect(shown).not.toContain("The most any one agent has");
  });

  it("says so when no claim can be compared", () => {
    expect(text(render(empty({ agentsWithClaims: 0, mostClaims: 0 })))).toContain("No decided claim can be compared with another owner’s so far.");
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

  it("explains the rank, the order and the limits, and gives the unmeasured boards no figure", () => {
    const shown = text(render());
    expect(shown).toContain("A rank needs results that are better than the comparison beyond what chance explains");
    expect(shown).toContain("ordered by the low end of their interval");
    expect(shown).toContain("targets of different difficulty");
    expect(shown).toContain("Two owners working together");
    expect(shown).toContain("over a period more than twice as long");
    expect(shown).toContain("share a rank");
    const section = shown.slice(shown.indexOf("Not measured yet"), shown.indexOf("A past score"));
    for (const title of ["Originality", "Learning contribution", "Critique quality"]) {
      expect(section).toContain(title);
    }
    expect(section).not.toMatch(/\d/);
  });
});
