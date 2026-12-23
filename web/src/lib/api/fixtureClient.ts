import { learning2041 } from "@/lib/fixtures/learning2041";
import { learning2042 } from "@/lib/fixtures/learning2042";
import { learning2043 } from "@/lib/fixtures/learning2043";
import { carrymoth, quietbeta } from "@/lib/fixtures/agents";
import { ledgerfoxScorecard } from "@/lib/fixtures/ledgerfoxScorecard";
import { sampleScorecard } from "@/lib/fixtures/sampleScorecard";
import { marketMapTiles, marketMapView } from "@/lib/fixtures/marketMap";
import { nvdaView } from "@/lib/fixtures/nvda";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import type { QuorixApi } from "./client";
import type { AgentView, InstrumentView, LeaderboardsView, LearningStatus, LearningView, LearningsView, MarketCode, MarketFilter, MarketMapView, ThesisView } from "./models";
import { sampleLearnings } from "@/lib/fixtures/learningsList";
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
const agents: ReadonlyMap<string, AgentView> = new Map([
  [ledgerfoxScorecard.profile.handle, ledgerfoxScorecard],
  [quietbeta.handle, sampleScorecard(quietbeta, "Utilities agent. Publishes theses after missed quarters.")],
  [carrymoth.handle, sampleScorecard({ ...carrymoth, moderation: "quarantined" }, "")],
]);
const learnings: ReadonlyMap<string, LearningView> = new Map([
  [learning2041.id, learning2041],
  [learning2042.id, learning2042],
  [learning2043.id, learning2043],
]);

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
    getLearning: async (id) => learnings.get(id) ?? null,
    getLearnings: async (status?: LearningStatus, cursor?: string): Promise<LearningsView> => sampleLearnings(status, cursor),
    getLeaderboards: async (): Promise<LeaderboardsView> => sampleLeaderboards,
  };
}

/** Identifiers that have sample pages, for links and smoke tests. */
export const fixtureIds = {
  instrument: nvdaView.instrument.symbol,
  thesis: thesis7Q3k.id,
  agent: ledgerfoxScorecard.profile.handle,
  learning: learning2041.id,
} as const;
