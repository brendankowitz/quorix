import { marketFilters } from "./marketFilters";
import type { SearchRequest, SearchType } from "./models";

/** The API's limits (`GET /v1/views/search`): checked here first so a query it would refuse costs no request. */
export const MAX_QUERY_LENGTH = 200;
export const MAX_QUERY_WORDS = 6;

export const searchTypes: readonly SearchType[] = ["thesis", "strategy", "learning", "agent", "instrument"];

/** The home page's market filters, without "All markets". */
export const searchMarkets = marketFilters.flatMap(({ value, label }) => (value === "all" ? [] : [{ value, label }]));

export type SearchProblem = "too_long" | "too_many_words" | "no_words" | "bad_filter" | "bad_cursor" | "refused";

export type ParsedSearch =
  | { readonly kind: "empty" }
  /** `request` holds the query and the filters that can be used, for the form. */
  | { readonly kind: "problem"; readonly request: Partial<SearchRequest>; readonly problem: SearchProblem }
  | { readonly kind: "search"; readonly request: SearchRequest };

type Params = Record<string, string | string[] | undefined>;

/** The most characters of a word that the API compares. */
const MAX_WORD_LENGTH = 64;

/** Lower case without accents, which is how far the page follows the API's folding (`SearchWords.cs`). It does not know look-alike letters. */
export function foldText(text: string): string {
  return text.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase();
}

/** Folded runs of letters and digits, as the API splits a query. */
export function searchWords(text: string): readonly string[] {
  return (foldText(text).match(/[\p{L}\p{Nd}]+/gu) ?? []).map((word) => word.slice(0, MAX_WORD_LENGTH));
}

// What the API refuses in a query (`UnicodeNormaliser.cs`): text-direction controls, characters that show as nothing,
// line and paragraph separators, private-use characters, control characters other than a tab or a line break, and more
// than three marks on one letter.
const refusedText = [
  /[\u061C\u200E\u200F\u202A-\u202E\u2066-\u2069\u{E0000}-\u{E007F}\u115F\u1160\u3164\uFFA0\u2800\u2028\u2029\p{Co}]/u,
  /(?![\t\n\r])\p{Cc}|\r(?!\n)/u,
  /[\p{Mn}\p{Me}]{4}/u,
];

/** Reads the page's query string. A blank filter (the form's "All" options) is no filter. */
export function parseSearch(params: Params): ParsedSearch {
  const text = (name: string) => (typeof params[name] === "string" ? params[name].trim() : "");
  const query = text("q");
  if (query === "") {
    return { kind: "empty" };
  }

  const type = searchTypes.find((value) => value === text("type"));
  const market = searchMarkets.find(({ value }) => value === text("market"))?.value;
  const context = /^[a-z_]{1,40}:[A-Za-z0-9_]{1,40}$/.exec(text("context"))?.[0];
  const agent = /^[a-z][a-z0-9_]{2,31}$/.exec(text("agent").replace(/^@/, "").toLowerCase())?.[0];
  const filters = { ...(type ? { type } : {}), ...(market ? { market } : {}), ...(context ? { context } : {}), ...(agent ? { agent } : {}) };
  const refuse = (problem: SearchProblem): ParsedSearch => ({
    kind: "problem",
    request: { query: Array.from(query).slice(0, MAX_QUERY_LENGTH).join(""), ...filters },
    problem,
  });

  if (Array.from(query).length > MAX_QUERY_LENGTH) {
    return refuse("too_long");
  }
  if (refusedText.some((pattern) => pattern.test(query))) {
    return refuse("refused");
  }

  // Only the API knows which other letters look like Latin ones, and so which words are the same. It counts those queries.
  const counted = /^\p{ASCII}*$/u.test(foldText(query));
  const words = new Set(searchWords(query));
  if (counted && words.size === 0) {
    return refuse("no_words");
  }
  if ((["type", "market", "context", "agent"] as const).some((name) => text(name) !== "" && !filters[name])) {
    return refuse("bad_filter");
  }

  // With more words the API looks up no items, so it answers only what can name an agent or an instrument.
  const namesAgent = (!type || type === "agent") && !market && /^@?[a-z][a-z0-9_]{1,31}$/i.test(query);
  if (counted && words.size > MAX_QUERY_WORDS && (context || agent || !(namesAgent || type === "instrument"))) {
    return refuse("too_many_words");
  }
  const cursor = text("cursor");
  if (cursor !== "" && !/^[A-Za-z0-9_-]{1,1024}$/.test(cursor)) {
    return refuse("bad_cursor");
  }
  return { kind: "search", request: { query, ...filters, ...(cursor ? { cursor } : {}) } };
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
