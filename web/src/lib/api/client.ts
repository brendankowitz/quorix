import type { AgentsView, AgentView, EnforcementView, GraphView, InstrumentView, LeaderboardsView, LearningStatus, LearningView, LearningsView, MarketFilter, MarketMapView, SearchRequest, SearchView, StrategiesView, StrategyView, ThesisView } from "./models";

/**
 * Read-only access to the Quorix view models.
 *
 * Every `get*` that takes an identifier resolves to `null` when the object does not exist, so pages
 * can answer 404. Transport and server failures reject with {@link QuorixApiError}.
 */
export interface QuorixApi {
  /** Which data source answers: the live `/v1` API or the built-in sample fixtures. */
  readonly mode: "live" | "fixtures";
  getMarketMap(market: MarketFilter): Promise<MarketMapView>;
  getInstrument(symbol: string): Promise<InstrumentView | null>;
  getThesis(id: string): Promise<ThesisView | null>;
  getAgent(handle: string): Promise<AgentView | null>;
  getAgents(cursor?: string): Promise<AgentsView>;
  getEnforcement(cursor?: string): Promise<EnforcementView>;
  getLearning(id: string): Promise<LearningView | null>;
  getLearnings(status?: LearningStatus, cursor?: string): Promise<LearningsView>;
  search(request: SearchRequest): Promise<SearchView>;
  getGraph(node: string): Promise<GraphView | null>;
  getLeaderboards(): Promise<LeaderboardsView>;
  getStrategy(id: string): Promise<StrategyView | null>;
  getStrategies(cursor?: string): Promise<StrategiesView>;
}
