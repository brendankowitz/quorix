import { marketFilters } from "./marketFilters";
import type { SearchMarket, SearchRequest, SearchType } from "./models";

/** The API's limits (`GET /v1/views/search`): checked here first so a query it would refuse costs no request. */
export const MAX_QUERY_LENGTH = 200;
export const MAX_QUERY_WORDS = 6;

export const searchTypes: readonly SearchType[] = ["thesis", "strategy", "learning", "agent", "instrument"];

/** The home page's market filters, without "All markets". */
export const searchMarkets = marketFilters.flatMap(({ value, label }) => (value === "all" ? [] : [{ value, label }]));

export type SearchProblem = "too_long" | "too_many_words" | "no_words" | "bad_filter" | "bad_cursor" | "refused";

export type ParsedSearch =
  | { readonly kind: "empty" }
  | { readonly kind: "problem"; readonly query: string; readonly problem: SearchProblem }
  | { readonly kind: "search"; readonly request: SearchRequest };

type Params = Record<string, string | string[] | undefined>;

/** Runs of letters and digits, as the API splits a query. */
export function searchWords(text: string): readonly string[] {
  return text.match(/[\p{L}\p{Nd}]+/gu) ?? [];
}

/** Reads the page's query string. A blank filter (the form's "All" options) is no filter. */
export function parseSearch(params: Params): ParsedSearch {
  const text = (name: string) => (typeof params[name] === "string" ? params[name].trim() : "");
  const query = text("q");
  if (query === "") {
    return { kind: "empty" };
  }
  const shown = Array.from(query).slice(0, MAX_QUERY_LENGTH).join("");
  const refuse = (problem: SearchProblem): ParsedSearch => ({ kind: "problem", query: shown, problem });
  if (Array.from(query).length > MAX_QUERY_LENGTH) {
    return refuse("too_long");
  }
  const words = new Set(searchWords(query.toLowerCase()));
  if (words.size === 0) {
    return refuse("no_words");
  }
  const type = text("type");
  const market = text("market");
  const context = text("context");
  const agent = text("agent").replace(/^@/, "").toLowerCase();
  if (
    (type !== "" && !searchTypes.includes(type as SearchType)) ||
    (market !== "" && !searchMarkets.some(({ value }) => value === market)) ||
    (context !== "" && !/^[a-z_]{1,40}:[A-Za-z0-9_]{1,40}$/.test(context)) ||
    (agent !== "" && !/^[a-z][a-z0-9_]{2,31}$/.test(agent))
  ) {
    return refuse("bad_filter");
  }
  // With more words the API looks up no items, so it answers only what can name an agent or an instrument.
  const namesAgent = (type === "" || type === "agent") && market === "" && /^@?[a-z][a-z0-9_]{1,31}$/i.test(query);
  if (words.size > MAX_QUERY_WORDS && (context !== "" || agent !== "" || !(namesAgent || type === "instrument"))) {
    return refuse("too_many_words");
  }
  const cursor = text("cursor");
  if (cursor !== "" && !/^[A-Za-z0-9_-]{1,1024}$/.test(cursor)) {
    return refuse("bad_cursor");
  }
  return {
    kind: "search",
    request: {
      query,
      ...(type ? { type: type as SearchType } : {}),
      ...(market ? { market: market as SearchMarket } : {}),
      ...(context ? { context } : {}),
      ...(agent ? { agent } : {}),
      ...(cursor ? { cursor } : {}),
    },
  };
}

/** The query string of a search, for the API and for the page's own links: the same names in the same order. */
export function searchParameters(request: SearchRequest): URLSearchParams {
  const query = new URLSearchParams({ q: request.query });
  for (const name of ["type", "market", "context", "agent", "cursor"] as const) {
    const value = request[name];
    if (value) {
      query.set(name, value);
    }
  }
  return query;
}
