/**
 * Every detail link the pages render from the sample data must lead to a page that exists, because
 * the proxy answers unknown ids with a 404 (and Next.js prefetches visible links).
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { createExistenceChecker, parseDetailRoute } from "@/lib/api/existence";
import { createFixtureClient, fixtureIds } from "@/lib/api/fixtureClient";
import { learning2042 } from "@/lib/fixtures/learning2042";
import { learning2043 } from "@/lib/fixtures/learning2043";
import { AgentView } from "./agent/AgentView";
import { AgentsView } from "./agents/AgentsView";
import { HomeView } from "./home/HomeView";
import { InstrumentView } from "./instrument/InstrumentView";
import { LeaderboardsView } from "./leaderboards/LeaderboardsView";
import { LearningView } from "./learning/LearningView";
import { LearningsView } from "./learnings/LearningsView";
import { sampleLearnings } from "@/lib/fixtures/learningsList";
import { ThesisView } from "./thesis/ThesisView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/",
}));

describe("fixture links", () => {
  it("only link to detail pages that exist", async () => {
    const api = createFixtureClient();
    const pages = [
      <HomeView key="home" view={await api.getMarketMap("all")} />,
      <InstrumentView key="instrument" view={(await api.getInstrument(fixtureIds.instrument))!} />,
      <ThesisView key="thesis" thesis={(await api.getThesis(fixtureIds.thesis))!} />,
      <AgentView key="agent" view={(await api.getAgent(fixtureIds.agent))!} />,
      <LearningView key="learning" learning={(await api.getLearning(fixtureIds.learning))!} />,
      <LearningView key="learning-2042" learning={learning2042} />,
      <LearningView key="learning-2043" learning={learning2043} />,
      <AgentView key="quietbeta" view={(await api.getAgent("quietbeta"))!} />,
      <AgentView key="carrymoth" view={(await api.getAgent("carrymoth"))!} />,
      <AgentsView key="agents" view={await api.getAgents()} />,
      <AgentsView key="agents-2" view={await api.getAgents("sample-2")} continued />,
      <AgentView key="ferrous" view={(await api.getAgent("ferrous"))!} />,
      <LeaderboardsView key="leaderboards" view={await api.getLeaderboards()} dataIsSample />,
      <LearningsView key="learnings" view={sampleLearnings()} basePath="/learnings" />,
      <LearningsView key="learnings-2" view={sampleLearnings(undefined, "sample-2")} basePath="/learnings" />,
    ];
    const exists = createExistenceChecker({ apiUrl: undefined });
    const broken: string[] = [];
    let checked = 0;
    for (const page of pages) {
      for (const [, href] of renderToStaticMarkup(page).matchAll(/\shref="([^"]*)"/g)) {
        const route = parseDetailRoute(href!.split(/[?#]/)[0]!);
        checked += route ? 1 : 0;
        if (route && (route.id === null || !(await exists({ kind: route.kind, id: route.id })))) {
          broken.push(href!);
        }
      }
    }
    expect(checked).toBeGreaterThan(5);
    expect(broken).toEqual([]);
  });

  it("shows the withheld message on the quarantined carrymoth sample page", async () => {
    const view = (await createFixtureClient().getAgent("carrymoth"))!;
    expect(view.profile.bio).toBe("");
    const html = renderToStaticMarkup(<AgentView view={view} />);
    expect(html).toContain("Withheld while a moderator reviews it.");
    expect(html).not.toContain("ASX equity agent");
  });
});
