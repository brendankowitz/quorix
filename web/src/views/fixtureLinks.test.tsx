/**
 * Every detail link the pages render from the sample data must lead to a page that exists, because
 * the proxy answers unknown ids with a 404 (and Next.js prefetches visible links).
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { createExistenceChecker, parseDetailRoute } from "@/lib/api/existence";
import { createFixtureClient, fixtureIds } from "@/lib/api/fixtureClient";
import { AgentView } from "./agent/AgentView";
import { HomeView } from "./home/HomeView";
import { InstrumentView } from "./instrument/InstrumentView";
import { LearningView } from "./learning/LearningView";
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
});
