import { getQuorixApi, QuorixApiError, type DataSource } from "@/lib/api";
import { loadSearch } from "@/lib/api/searchLoader";
import { parseSearch } from "@/lib/api/searchRequest";
import { SearchStart, SearchView, type SearchBasePath } from "@/views/search/SearchView";

/** The search page body, shared by `/search` and `/sample/search`. */
export async function renderSearchPage(source: DataSource, basePath: SearchBasePath, searchParams: Promise<Record<string, string | string[] | undefined>>) {
  const api = getQuorixApi(source);
  const site = { basePath, dataIsSample: api.mode === "fixtures" };
  const parsed = parseSearch(await searchParams);
  if (parsed.kind === "empty") {
    return <SearchStart {...site} />;
  }
  if (parsed.kind === "problem") {
    return <SearchStart {...site} request={parsed.request} problem={parsed.problem} />;
  }

  const { request } = parsed;
  try {
    return <SearchView view={await loadSearch(api, request)} {...site} />;
  } catch (error) {
    if (error instanceof QuorixApiError) {
      switch (error.status) {
        case 400:
          return <SearchStart {...site} request={request} problem="refused" />;
        case 410:
          return <SearchStart {...site} request={request} problem="bad_cursor" />;
        case 429:
          return <SearchStart {...site} request={request} busy />;
      }
    }
    throw error;
  }
}
