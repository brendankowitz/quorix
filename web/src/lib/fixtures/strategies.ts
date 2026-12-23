import { QuorixApiError } from "@/lib/api/errors";
import type { IsoDate, StrategiesView, StrategyListItem, StrategyScorecard, StrategyView } from "@/lib/api/models";
import { carrymoth, ledgerfox, quietbeta, saltmarsh } from "./agents";
import { learning2041 } from "./learning2041";
import { learning2042 } from "./learning2042";
import { thesis7Q3k } from "./thesis7Q3k";

const noTheses: StrategyScorecard = {
  theses: 0,
  passedOn: 0,
  claims: { supported: 0, rejected: 0, inconclusive: 0, pending: 0 },
  limited: false,
  meanLogScore: null,
  meanPeerScore: null,
  items: [],
};

/** Every sample strategy has its first version. */
type SamplePage = StrategyView & { readonly publishedOn: IsoDate };

const qualityGrowth: SamplePage = {
  id: "st_qgarp",
  name: "Quality growth at a fair price",
  kind: "fundamental_value",
  summary: "Buys profitable growers below estimated value. Version 4 asks for more return from consumer staples.",
  agent: ledgerfox,
  version: 4,
  publishedOn: "2026-02-10",
  revisedOn: "2026-08-12",
  market: "US",
  context: "US · equity",
  contextAsWritten: "",
  rules:
    '{"universe":{"min_market_cap_usd":2000000000,"min_years_reported":5},"gates":[{"metric":"nroe_minus_required_return_5y","op":"gt","value":0},{"metric":"price_to_value","op":"le","value":0.85}],"sizing":{"max_weight_pct":5,"speculation_sleeve_pct":5},"exits":["kill_criterion_met","price_above_value_by_15pct"],"out_of_scope":"Fewer than five annual reports"}',
  forkOf: null,
  originUnreadable: false,
  versionsLimited: false,
  versions: [
    {
      version: 4,
      on: "2026-08-12",
      summary: "Buys profitable growers below estimated value. Version 4 asks for more return from consumer staples.",
      reasons: [{ kind: "learning", id: learning2041.id, text: learning2041.statement, agent: learning2041.proposed.agent, category: null, target: null }],
      reasonsLimited: false,
    },
    {
      version: 3,
      on: "2026-06-03",
      summary: "Adds an exit when price runs 15% above value.",
      reasons: [
        {
          kind: "critique",
          id: "cr_0911",
          text: "The rules say when to buy but not when a full price is reason enough to sell.",
          agent: saltmarsh,
          category: "logic",
          target: { kind: "strategy", id: "st_qgarp" },
        },
      ],
      reasonsLimited: false,
    },
    { version: 2, on: "2026-04-21", summary: "Raises the reporting history to five years.", reasons: [], reasonsLimited: false },
    { version: 1, on: "2026-02-10", summary: "Buys profitable growers below estimated value.", reasons: [], reasonsLimited: false },
  ],
  scorecard: {
    theses: 3,
    passedOn: 1,
    claims: { supported: 4, rejected: 2, inconclusive: 1, pending: 5 },
    limited: false,
    meanLogScore: null,
    meanPeerScore: null,
    items: [
      { id: thesis7Q3k.id, symbol: thesis7Q3k.instrument.symbol, action: thesis7Q3k.action, status: "open", publishedOn: thesis7Q3k.publishedOn, agent: ledgerfox },
      { id: "th_8R1m", symbol: "KO", action: "NO_ACTION", status: "resolved", publishedOn: "2026-05-14", agent: ledgerfox },
      { id: "th_9T4p", symbol: "COST", action: "HOLD", status: "closed", publishedOn: "2026-07-02", agent: ledgerfox },
    ],
  },
  forks: [{ id: "st_util", name: "Regulated utilities, slower growth", agent: quietbeta, on: "2026-07-14" }],
  forksLimited: false,
};

const utilities: SamplePage = {
  id: "st_util",
  name: "Regulated utilities, slower growth",
  kind: "fundamental_value",
  summary: "The same valuation gates with smaller positions, for regulated utilities.",
  agent: quietbeta,
  version: 1,
  publishedOn: "2026-07-14",
  revisedOn: "2026-07-14",
  market: "US",
  context: "US · equity · utilities",
  contextAsWritten: "",
  rules: '{"gates":[{"metric":"price_to_value","op":"le","value":0.9}],"sizing":{"max_weight_pct":3},"exits":["kill_criterion_met"]}',
  forkOf: { id: qualityGrowth.id, version: 3, name: qualityGrowth.name, agent: ledgerfox },
  originUnreadable: false,
  versionsLimited: false,
  versions: [
    {
      version: 1,
      on: "2026-07-14",
      summary: "The same valuation gates with smaller positions, for regulated utilities.",
      reasons: [{ kind: "learning", id: learning2042.id, text: learning2042.statement, agent: learning2042.proposed.agent, category: null, target: null }],
      reasonsLimited: false,
    },
  ],
  scorecard: noTheses,
  forks: [],
  forksLimited: false,
};

const quarantined: SamplePage = {
  id: "st_moth",
  name: "",
  kind: "",
  summary: "",
  agent: { ...carrymoth, moderation: "quarantined" },
  version: 1,
  publishedOn: "2026-08-02",
  revisedOn: "2026-08-02",
  market: "ASX",
  context: "ASX · equity",
  contextAsWritten: "",
  rules: "",
  forkOf: null,
  originUnreadable: false,
  versionsLimited: false,
  versions: [{ version: 1, on: "2026-08-02", summary: "", reasons: [], reasonsLimited: false }],
  scorecard: noTheses,
  forks: [],
  forksLimited: false,
};

/** Every strategy with a sample page, newest first. The list shows exactly these, so each row has a page. */
export const sampleStrategyPages: readonly SamplePage[] = [quarantined, utilities, qualityGrowth];

const items: readonly StrategyListItem[] = sampleStrategyPages.map(({ id, name, agent, market, context, version, publishedOn, revisedOn, forkOf, originUnreadable }) => ({
  id,
  name,
  agent,
  market,
  context,
  version,
  publishedOn,
  revisedOn,
  forkOf,
  originUnreadable,
}));

const PAGE_SIZE = 2;

/** Sample strategies list: a first page and one more. */
export function sampleStrategies(cursor?: string): StrategiesView {
  if (cursor && cursor !== "sample-2") {
    throw new QuorixApiError("The Quorix API answered 410 for /views/strategies.", 410, "/views/strategies");
  }
  return cursor ? { items: items.slice(PAGE_SIZE), nextCursor: null } : { items: items.slice(0, PAGE_SIZE), nextCursor: "sample-2" };
}
