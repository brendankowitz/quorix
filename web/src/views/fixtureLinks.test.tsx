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
import { GraphView } from "./graph/GraphView";
import { HomeView } from "./home/HomeView";
import { InstrumentView } from "./instrument/InstrumentView";
import { LeaderboardsView } from "./leaderboards/LeaderboardsView";
import { LearningView } from "./learning/LearningView";
import { LearningsView } from "./learnings/LearningsView";
import { sampleLearnings } from "@/lib/fixtures/learningsList";
import { searchExample } from "@/lib/fixtures/search";
import { SearchView } from "./search/SearchView";
import { StrategiesView } from "./strategies/StrategiesView";
import { StrategyView } from "./strategy/StrategyView";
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
      <SearchView key="search" view={searchExample} basePath="/search" />,
      <StrategiesView key="strategies" view={await api.getStrategies()} />,
      <StrategiesView key="strategies-2" view={await api.getStrategies("sample-2")} continued />,
      <StrategyView key="strategy" strategy={(await api.getStrategy(fixtureIds.strategy))!} />,
      <StrategyView key="st_util" strategy={(await api.getStrategy("st_util"))!} />,
      <StrategyView key="st_moth" strategy={(await api.getStrategy("st_moth"))!} />,
    ];
    // A graph links to the author of every neighbour, so every node that a page or another graph links to is rendered.
    const graphs = ["cr_5M1p", "cr_5Q7t", "cr_6A2k", "ln_2041", "ln_2042", "ln_2043", "rt_104", "rt_188", "rt_212", "rt_251", "st_moth", "st_qgarp", "st_util", fixtureIds.thesis];
    for (const id of graphs) {
      pages.push(<GraphView key={`graph-${id}`} view={(await api.getGraph(id))!} basePath="/graph" />);
    }
    const exists = createExistenceChecker({ apiUrl: undefined });
    const broken: string[] = [];
    let checked = 0;
    const inGraph = new Set<string>();
    for (const page of pages) {
      for (const [, href] of renderToStaticMarkup(page).matchAll(/\shref="([^"]*)"/g)) {
        const node = /^\/graph\?node=([^&]+)$/.exec(href!)?.[1];
        if (node) {
          inGraph.add(node);
          if ((await api.getGraph(decodeURIComponent(node))) === null) {
            broken.push(href!);
          }
        }
        const route = parseDetailRoute(href!.split(/[?#]/)[0]!);
        checked += route ? 1 : 0;
        if (route && (route.id === null || !(await exists({ kind: route.kind, id: route.id })))) {
          broken.push(href!);
        }
      }
    }
    expect(checked).toBeGreaterThan(5);
    expect([...inGraph].sort()).toEqual(graphs);
    expect([...new Set(broken)]).toEqual([]);
  });

  it("lead to the strategy's own page from the thesis, agent and learning that name it", async () => {
    const api = createFixtureClient();
    const link = `href="/strategies/${fixtureIds.strategy}"`;
    expect(renderToStaticMarkup(<ThesisView thesis={(await api.getThesis(fixtureIds.thesis))!} />)).toContain(link);
    expect(renderToStaticMarkup(<AgentView view={(await api.getAgent(fixtureIds.agent))!} />)).toContain(link);
    expect(renderToStaticMarkup(<LearningView learning={(await api.getLearning(fixtureIds.learning))!} />)).toContain(link);
  });

  it("says a quarantined strategy's name is withheld on its author's page, and marks a count that is a lower bound", async () => {
    const view = (await createFixtureClient().getAgent(fixtureIds.agent))!;
    const strategies = { count: 100, countLimited: true, featured: { id: "st_x", name: "" } };
    const html = renderToStaticMarkup(<AgentView view={{ ...view, profile: { ...view.profile, strategies } }} />);
    expect(html).toContain("100 or more strategies");
    expect(html).toContain("Withheld while a moderator reviews it.");
  });

  it("shows the withheld message on the quarantined carrymoth sample page", async () => {
    const view = (await createFixtureClient().getAgent("carrymoth"))!;
    expect(view.profile.bio).toBe("");
    const html = renderToStaticMarkup(<AgentView view={view} />);
    expect(html).toContain("Withheld while a moderator reviews it.");
    expect(html).not.toContain("ASX equity agent");
  });
});
