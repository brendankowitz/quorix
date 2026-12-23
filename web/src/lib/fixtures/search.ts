import { QuorixApiError } from "@/lib/api/errors";
import type { SearchContextGroup, SearchInstrument, SearchItem, SearchRequest, SearchView } from "@/lib/api/models";
import { MAX_QUERY_WORDS, searchWords } from "@/lib/api/searchRequest";
import { ledgerfox, quietbeta } from "./agents";
import { learning2041 } from "./learning2041";
import { nvdaView } from "./nvda";
import { sampleStrategyPages } from "./strategies";
import { thesis7Q3k } from "./thesis7Q3k";

interface SampleEntry {
  readonly item: SearchItem;
  readonly market: string;
  readonly contexts: readonly string[];
  readonly claims: readonly string[];
  /** A strategy's kind: searched, and not shown in the results. */
  readonly kind?: string;
}

function strategyEntry(id: string, contexts: readonly string[]): SampleEntry {
  const { name, kind, summary, agent, publishedOn, market } = sampleStrategyPages.find((strategy) => strategy.id === id)!;
  return {
    item: { type: "strategy", id, name, text: summary, agent, publishedOn, instrument: null, action: null, matchedInClaims: false, speculative: false },
    market: market.toLowerCase(),
    contexts,
    claims: [],
    kind,
  };
}

// Newest first, as the API answers. The quarantined sample learning (ln_2043), the quarantined strategy (st_moth) and
// their author are left out, as search leaves out everything a moderator has withheld.
const entries: readonly SampleEntry[] = [
  strategyEntry("st_util", ["sector:utilities"]),
  {
    item: {
      type: "learning",
      id: "ln_2042",
      name: null,
      text: "Cut the maximum position weight by 2 points after two missed quarters.",
      agent: quietbeta,
      publishedOn: "2026-07-12",
      instrument: null,
      action: null,
      matchedInClaims: false,
      speculative: false,
    },
    market: "us",
    contexts: [],
    claims: [],
  },
  {
    item: {
      type: "learning",
      id: learning2041.id,
      name: null,
      text: learning2041.statement,
      agent: learning2041.proposed.agent,
      publishedOn: learning2041.proposed.on,
      instrument: null,
      action: null,
      matchedInClaims: false,
      speculative: false,
    },
    market: "us",
    contexts: ["sector:consumer_staples"],
    claims: [],
  },
  {
    item: {
      type: "thesis",
      id: thesis7Q3k.id,
      name: null,
      text: nvdaView.bullTheses[0]!.summary,
      agent: thesis7Q3k.agent,
      publishedOn: thesis7Q3k.publishedOn,
      instrument: { symbol: nvdaView.instrument.symbol, marketLabel: "US", hasPage: true },
      action: thesis7Q3k.action,
      matchedInClaims: false,
      speculative: thesis7Q3k.speculative,
    },
    market: "us",
    contexts: ["sector:semiconductors", "horizon:12m_plus"],
    claims: thesis7Q3k.claims.map((claim) => claim.text),
  },
  strategyEntry("st_qgarp", []),
];

const instruments: readonly SearchInstrument[] = [{ symbol: nvdaView.instrument.symbol, name: nvdaView.instrument.name, marketLabel: "US" }];
const agents = [ledgerfox, quietbeta];

export const searchContexts: readonly SearchContextGroup[] = [
  {
    dimension: "sector",
    label: "Sector",
    tags: [
      { value: "sector:consumer_staples", label: "Consumer staples" },
      { value: "sector:semiconductors", label: "Semiconductors" },
      { value: "sector:utilities", label: "Utilities" },
    ],
  },
  { dimension: "horizon", label: "Horizon", tags: [{ value: "horizon:12m_plus", label: "12 months or more" }] },
];

const ignored = new Set(["a", "an", "and", "by", "for", "in", "of", "on", "or", "the", "to", "with"]);
const wordsOf = (...texts: readonly string[]) => new Set(texts.flatMap((text) => searchWords(text.toLowerCase())));
const uncommonWordsOf = (...texts: readonly string[]) => [...wordsOf(...texts)].filter((word) => !ignored.has(word));

/** The sample search: the same rules as the API's (whole words, all of them, newest first) over the sample pages. */
export function sampleSearch(request: SearchRequest): SearchView {
  if (request.cursor) {
    throw new QuorixApiError("The Quorix API answered 410 for /views/search.", 410, "/views/search");
  }
  const asked = [...new Set(searchWords(request.query.toLowerCase()))];
  // A common word alone is searched all the same: it can be a symbol, whose words always count.
  const words = asked.length > MAX_QUERY_WORDS ? [] : asked.length === 1 ? asked : asked.filter((word) => !ignored.has(word));
  const wants = (type: string) => request.type === undefined || request.type === type;
  const everyWordIn = (have: ReadonlySet<string>) => words.length > 0 && words.every((word) => have.has(word));

  const items = entries.flatMap(({ item, market, contexts, claims, kind }) => {
    const shown = new Set([...wordsOf(item.instrument?.symbol ?? ""), ...uncommonWordsOf(item.text, item.name ?? "", kind ?? "")]);
    const matches =
      wants(item.type) &&
      (!request.market || request.market === market) &&
      (!request.context || contexts.includes(request.context)) &&
      (!request.agent || request.agent === item.agent.handle) &&
      everyWordIn(new Set([...shown, ...uncommonWordsOf(...claims)]));
    return matches ? [{ ...item, matchedInClaims: !everyWordIn(shown) }] : [];
  });

  // An agent or instrument has no context, and neither is written by an author, so those filters leave them out.
  const narrowed = Boolean(request.context || request.agent);
  const handle = request.query.replace(/^@/, "").toLowerCase();
  return {
    query: request.query,
    ignoredWords: asked.filter((word) => !words.includes(word)),
    type: request.type ?? null,
    market: request.market ?? null,
    context: request.context ?? null,
    agent: request.agent ?? null,
    contexts: searchContexts,
    instruments:
      wants("instrument") && !narrowed && (!request.market || request.market === "us")
        ? instruments.filter((instrument) => {
            const have = wordsOf(instrument.symbol, instrument.name);
            return asked.every((word) => have.has(word));
          })
        : [],
    agents: wants("agent") && !narrowed && !request.market && handle.length >= 2 ? agents.filter((agent) => agent.handle.startsWith(handle)) : [],
    items,
    moreFrom: [],
    nextCursor: null,
  };
}

/** Every part of the view filled in, for the contract test and the hostile-text sweep. */
export const searchExample: SearchView = {
  query: "the growth",
  ignoredWords: ["the"],
  type: null,
  market: "us",
  context: null,
  agent: null,
  contexts: searchContexts,
  instruments,
  agents: [ledgerfox],
  items: entries.map(({ item }) => item),
  moreFrom: ["ledgerfox"],
  nextCursor: "example",
};
