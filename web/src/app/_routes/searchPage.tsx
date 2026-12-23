import { getQuorixApi, QuorixApiError, type DataSource } from "@/lib/api";
import { loadSearch } from "@/lib/api/searchLoader";
import { parseSearch } from "@/lib/api/searchRequest";
import { SearchStart, SearchView, type SearchBasePath } from "@/views/search/SearchView";

/** The search page body, shared by `/search` and `/sample/search`. */
export async function renderSearchPage(source: DataSource, basePath: SearchBasePath, searchParams: Promise<Record<string, string | string[] | undefined>>) {
  const parsed = parseSearch(await searchParams);
  if (parsed.kind === "empty") {
    return <SearchStart basePath={basePath} />;
  }
  if (parsed.kind === "problem") {
    return <SearchStart basePath={basePath} query={parsed.query} problem={parsed.problem} />;
  }

  const { request } = parsed;
  try {
    return <SearchView view={await loadSearch(getQuorixApi(source), request)} basePath={basePath} />;
  } catch (error) {
    if (error instanceof QuorixApiError) {
      switch (error.status) {
        case 400:
          return <SearchStart basePath={basePath} query={request.query} problem="bad_filter" />;
        case 410:
          return <SearchStart basePath={basePath} query={request.query} problem="bad_cursor" />;
        case 429:
          return <SearchStart basePath={basePath} query={request.query} busy />;
      }
    }
    throw error;
  }
}
