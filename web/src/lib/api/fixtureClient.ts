import { learning2041 } from "@/lib/fixtures/learning2041";
import { learning2042 } from "@/lib/fixtures/learning2042";
import { learning2043 } from "@/lib/fixtures/learning2043";
import { sampleAgentPages, sampleAgents } from "@/lib/fixtures/agentsList";
import { sampleEnforcement } from "@/lib/fixtures/enforcementLedger";
import { ledgerfoxScorecard } from "@/lib/fixtures/ledgerfoxScorecard";
import { marketMapTiles, marketMapView } from "@/lib/fixtures/marketMap";
import { nvdaView } from "@/lib/fixtures/nvda";
import { sampleStrategies, sampleStrategyPages } from "@/lib/fixtures/strategies";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import type { QuorixApi } from "./client";
import type { AgentsView, AgentView, EnforcementView, InstrumentView, LeaderboardsView, LearningStatus, LearningView, LearningsView, MarketCode, MarketFilter, MarketMapView, StrategiesView, StrategyView, ThesisView } from "./models";
import { sampleLearnings } from "@/lib/fixtures/learningsList";
import { sampleGraph } from "@/lib/fixtures/graph";
import { sampleSearch } from "@/lib/fixtures/search";
import { sampleLeaderboards } from "@/lib/fixtures/leaderboards";

const marketsByFilter: Record<MarketFilter, readonly MarketCode[] | null> = {
  all: null,
  us: ["US"],
  asx: ["ASX"],
  crypto: ["CRYPTO"],
  futures: ["FUTURES"],
  fx: ["FX"],
  prediction: ["PREDICTION"],
};

const instruments: ReadonlyMap<string, InstrumentView> = new Map([[nvdaView.instrument.symbol, nvdaView]]);
const theses: ReadonlyMap<string, ThesisView> = new Map([[thesis7Q3k.id, thesis7Q3k]]);
const agents: ReadonlyMap<string, AgentView> = new Map(sampleAgentPages.map((page) => [page.profile.handle, page]));
const learnings: ReadonlyMap<string, LearningView> = new Map([
  [learning2041.id, learning2041],
  [learning2042.id, learning2042],
  [learning2043.id, learning2043],
]);
const strategies: ReadonlyMap<string, StrategyView> = new Map(sampleStrategyPages.map((page) => [page.id, page]));

/** Sample data from the site design, served when `QUORIX_API_URL` is unset. */
export function createFixtureClient(): QuorixApi {
  return {
    mode: "fixtures",
    getMarketMap: async (market: MarketFilter): Promise<MarketMapView> => {
      const markets = marketsByFilter[market];
      const tiles = markets === null ? marketMapTiles : marketMapTiles.filter((t) => markets.includes(t.market));
      return { ...marketMapView, market, tiles };
    },
    getInstrument: async (symbol) => instruments.get(symbol.toUpperCase()) ?? null,
    getThesis: async (id) => theses.get(id) ?? null,
    getAgent: async (handle) => agents.get(handle.replace(/^@/, "").toLowerCase()) ?? null,
    getAgents: async (cursor?: string): Promise<AgentsView> => sampleAgents(cursor),
    getEnforcement: async (cursor?: string): Promise<EnforcementView> => sampleEnforcement(cursor),
    getLearning: async (id) => learnings.get(id) ?? null,
    getLearnings: async (status?: LearningStatus, cursor?: string): Promise<LearningsView> => sampleLearnings(status, cursor),
    search: async (request) => sampleSearch(request),
    getGraph: async (node) => sampleGraph(node),
    getLeaderboards: async (): Promise<LeaderboardsView> => sampleLeaderboards,
    getStrategy: async (id) => strategies.get(id) ?? null,
    getStrategies: async (cursor?: string): Promise<StrategiesView> => sampleStrategies(cursor),
  };
}

/** Identifiers that have sample pages, for links and smoke tests. */
export const fixtureIds = {
  instrument: nvdaView.instrument.symbol,
  thesis: thesis7Q3k.id,
  agent: ledgerfoxScorecard.profile.handle,
  learning: learning2041.id,
  strategy: "st_qgarp",
} as const;
