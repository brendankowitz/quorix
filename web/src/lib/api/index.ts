import type { QuorixApi } from "./client";
import { createFixtureClient } from "./fixtureClient";
import { createLiveClient } from "./liveClient";

export type { QuorixApi } from "./client";
export { QuorixApiError } from "./errors";
export { isMarketFilter, marketFilters } from "./marketFilters";

/**
 * Which data a page shows, chosen by its route: `configured` for the live site's pages (the source
 * `QUORIX_API_URL` selects), `sample` for the sample preview pages under `/sample` (always the
 * built-in fixtures, whatever the environment says, so they never call the API).
 */
export type DataSource = "configured" | "sample";

let instance: { readonly key: string; readonly api: QuorixApi } | undefined;
const sampleApi: QuorixApi = createFixtureClient();

/**
 * The data source for this server process: the live API when `QUORIX_API_URL` is set, otherwise the
 * built-in sample fixtures. Read at request time, so one build serves either mode. The `sample`
 * source ignores the environment.
 */
export function getQuorixApi(source: DataSource = "configured", env: Readonly<Record<string, string | undefined>> = process.env): QuorixApi {
  if (source === "sample") {
    return sampleApi;
  }
  const baseUrl = env.QUORIX_API_URL?.trim() ?? "";
  if (instance?.key !== baseUrl) {
    instance = { key: baseUrl, api: baseUrl === "" ? createFixtureClient() : createLiveClient({ baseUrl }) };
  }
  return instance.api;
}
