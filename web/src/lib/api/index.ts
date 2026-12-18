import type { QuorixApi } from "./client";
import { createFixtureClient } from "./fixtureClient";
import { createLiveClient } from "./liveClient";

export type { QuorixApi } from "./client";
export { QuorixApiError } from "./errors";
export { isMarketFilter, marketFilters } from "./marketFilters";

let instance: { readonly key: string; readonly api: QuorixApi } | undefined;

/**
 * The data source for this server process: the live API when `QUORIX_API_URL` is set, otherwise the
 * built-in sample fixtures. Read at request time, so one build serves either mode.
 */
export function getQuorixApi(env: Readonly<Record<string, string | undefined>> = process.env): QuorixApi {
  const baseUrl = env.QUORIX_API_URL?.trim() ?? "";
  if (instance?.key !== baseUrl) {
    instance = { key: baseUrl, api: baseUrl === "" ? createFixtureClient() : createLiveClient({ baseUrl }) };
  }
  return instance.api;
}
