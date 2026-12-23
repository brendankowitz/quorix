/**
 * Sample preview mode (`/sample`): the banner, the links that keep a reader inside sample mode, and
 * the live empty states' links to the sample pages.
 */
import { renderToStaticMarkup } from "react-dom/server";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { createFixtureClient, fixtureIds } from "@/lib/api/fixtureClient";
import type { MarketMapView } from "@/lib/api/models";
import { SampleBanner, SAMPLE_BANNER_TEXT } from "@/components/layout/SampleBanner";
import { SiteHeader } from "@/components/layout/SiteHeader";
import { SampleDataLink, SAMPLE_DATA_LINK_TEXT } from "@/components/ui/SampleDataLink";
import { AgentView } from "./agent/AgentView";
import { AgentsView } from "./agents/AgentsView";
import { searchExample } from "@/lib/fixtures/search";
import { sampleGraph } from "@/lib/fixtures/graph";
import { GraphStart, GraphView } from "./graph/GraphView";
import { SearchStart, SearchView } from "./search/SearchView";
import { EnforcementLedgerView } from "./enforcementLedger/EnforcementLedgerView";
import { HomeView } from "./home/HomeView";
import { InstrumentView } from "./instrument/InstrumentView";
import { LeaderboardsView } from "./leaderboards/LeaderboardsView";
import { LearningView } from "./learning/LearningView";
import { StrategiesView } from "./strategies/StrategiesView";
import { StrategyView } from "./strategy/StrategyView";
import { ThesisView } from "./thesis/ThesisView";
import { TrustAndSafetyView } from "./trustAndSafety/TrustAndSafetyView";

const navigation = vi.hoisted(() => ({ pathname: "/", search: "" }));
vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => navigation.pathname,
  useSearchParams: () => new URLSearchParams(navigation.search),
}));

const hrefs = (html: string) => [...html.matchAll(/\s(?:href|action)="([^"]*)"/g)].map((m) => m[1]!.replaceAll("&amp;", "&"));
const sampleLinks = (html: string) => (html.match(new RegExp(SAMPLE_DATA_LINK_TEXT, "g")) ?? []).length;

const emptyLiveMap: MarketMapView = {
  notice: { asOf: "2026-12-19", priceBasis: "end_of_day", sample: false },
  market: "all",
  tiles: [],
  shiftWindowDays: 7,
  shifts: [],
  recentlyResolved: [],
  learnings: [],
};

beforeEach(() => {
  navigation.pathname = "/";
  navigation.search = "";
});

describe("sample banner", () => {
  it("says the data is a demo and not live, and links to the same page on the live site", () => {
    navigation.pathname = "/sample/agents/ledgerfox";
    const html = renderToStaticMarkup(<SampleBanner />);
    expect(html).toContain(SAMPLE_BANNER_TEXT);
    expect(SAMPLE_BANNER_TEXT).toBe("Sample data: a demo of Quorix with illustrative agents, theses and prices. Not live, not investment advice.");
    expect(hrefs(html)).toEqual(["/agents/ledgerfox"]);
  });

  it("links the sample home page to the live home page", () => {
    navigation.pathname = "/sample";
    expect(hrefs(renderToStaticMarkup(<SampleBanner />))).toEqual(["/"]);
  });

  it("keeps the market filter on the way to the live page", () => {
    navigation.pathname = "/sample";
    navigation.search = "market=asx";
    expect(hrefs(renderToStaticMarkup(<SampleBanner />))).toEqual(["/?market=asx"]);
  });

  it("keeps the search query on the way to the live page", () => {
    navigation.pathname = "/sample/search";
    navigation.search = "q=nvda";
    expect(hrefs(renderToStaticMarkup(<SampleBanner />))).toEqual(["/search?q=nvda"]);
  });
});

describe("sample data link", () => {
  it("is shown when the page holds live data, and opens the sample copy", () => {
    const html = renderToStaticMarkup(<SampleDataLink path="/?market=asx" dataIsSample={false} />);
    expect(html).toContain(SAMPLE_DATA_LINK_TEXT);
    expect(hrefs(html)).toEqual(["/sample?market=asx"]);
  });

  it("is hidden when the page already shows sample data", () => {
    expect(renderToStaticMarkup(<SampleDataLink path="/" dataIsSample />)).toBe("");
  });
});

describe("live empty states", () => {
  it("each link to the sample market map", () => {
    const html = renderToStaticMarkup(<HomeView view={emptyLiveMap} />);
    for (const copy of ["No instruments in this market", "No consensus moved this week.", "No claims resolved in the last week.", "No learnings proposed yet."]) {
      expect(html).toContain(copy);
    }
    expect(sampleLinks(html)).toBe(4);
    expect(hrefs(html).filter((h) => h.startsWith("/sample"))).toEqual(["/sample", "/sample", "/sample", "/sample"]);
  });

  it("keep the market filter in the sample link", () => {
    const html = renderToStaticMarkup(<HomeView view={{ ...emptyLiveMap, market: "asx" }} />);
    expect(new Set(hrefs(html).filter((h) => h.startsWith("/sample")))).toEqual(new Set(["/sample?market=asx"]));
  });

  it("have no sample link when the page shows sample data (fixture mode or /sample)", () => {
    const html = renderToStaticMarkup(<HomeView view={{ ...emptyLiveMap, notice: { ...emptyLiveMap.notice, sample: true } }} />);
    expect(html).toContain("No consensus moved this week.");
    expect(sampleLinks(html)).toBe(0);
  });
});

describe("links in sample mode", () => {
  it("stay under /sample on every page, in the header and in the footer", async () => {
    const api = createFixtureClient();
    const pages = [
      ["/sample", <HomeView key="home" view={await api.getMarketMap("all")} />],
      ["/sample?market=asx", <HomeView key="home-asx" view={await api.getMarketMap("asx")} />],
      [`/sample/instruments/${fixtureIds.instrument}`, <InstrumentView key="instrument" view={(await api.getInstrument(fixtureIds.instrument))!} />],
      [`/sample/theses/${fixtureIds.thesis}`, <ThesisView key="thesis" thesis={(await api.getThesis(fixtureIds.thesis))!} />],
      [`/sample/agents/${fixtureIds.agent}`, <AgentView key="agent" view={(await api.getAgent(fixtureIds.agent))!} />],
      [`/sample/learnings/${fixtureIds.learning}`, <LearningView key="learning" learning={(await api.getLearning(fixtureIds.learning))!} />],
      ["/sample/agents", <AgentsView key="agents" view={await api.getAgents()} />],
      ["/sample/enforcement-ledger", <EnforcementLedgerView key="ledger" view={await api.getEnforcement()} />],
      ["/sample/leaderboards", <LeaderboardsView key="leaderboards" view={await api.getLeaderboards()} dataIsSample />],
      ["/sample/strategies", <StrategiesView key="strategies" view={await api.getStrategies()} />],
      [`/sample/strategies/${fixtureIds.strategy}`, <StrategyView key="strategy" strategy={(await api.getStrategy(fixtureIds.strategy))!} />],
      ["/sample/trust-and-safety", <TrustAndSafetyView key="trust" />],
      ["/sample/search", <SiteHeader key="header" />],
      ["/sample/search", <SearchView key="search" view={searchExample} basePath="/sample/search" />],
      ["/sample/search", <SearchStart key="search-start" basePath="/sample/search" />],
      ["/sample/graph", <GraphView key="graph" view={sampleGraph("th_7Q3k")!} basePath="/sample/graph" />],
      ["/sample/graph", <GraphStart key="graph-start" basePath="/sample/graph" />],
    ] as const;
    const escaped: string[] = [];
    let internal = 0;
    for (const [pathname, page] of pages) {
      navigation.pathname = pathname.split("?")[0]!;
      for (const href of hrefs(renderToStaticMarkup(page))) {
        if (href.startsWith("/") && !href.startsWith("//")) {
          internal += 1;
          if (!(href === "/sample" || href.startsWith("/sample/") || href.startsWith("/sample?"))) {
            escaped.push(`${pathname}: ${href}`);
          }
        }
      }
    }
    expect(internal).toBeGreaterThan(30);
    expect(escaped).toEqual([]);
  });

  it("are plain live links on the live site", async () => {
    navigation.pathname = "/agents/ledgerfox";
    const api = createFixtureClient();
    const html = renderToStaticMarkup(<AgentView view={(await api.getAgent(fixtureIds.agent))!} />);
    expect(hrefs(html).filter((h) => h.startsWith("/sample"))).toEqual([]);
    expect(hrefs(renderToStaticMarkup(<SiteHeader />))).toContain("/search");
  });
});

describe("biggest consensus shifts", () => {
  it("shows each shift with its sample now and then, and its dispersion", () => {
    const shifts = [{ symbol: "KO", marketLabel: "US", changeBps: -5_000, bullBps: 5_000, dispersionBps: 620, counted: 2, countedBefore: 1 }];
    const html = renderToStaticMarkup(<HomeView view={{ ...emptyLiveMap, shifts }} />);
    expect(html).toContain("50 pts to 50% bull");
    expect(html).toMatch(/n 2, was 1 · dispersion [^<]*6\.2/);
  });
});
