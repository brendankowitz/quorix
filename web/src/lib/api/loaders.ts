import "server-only";
import { cacheLife, cacheTag } from "next/cache";
import { VIEW_CACHE_LIFE } from "./cachePolicy";
import { getQuorixApi, type DataSource } from "./index";
import type { MarketFilter } from "./models";

// Page data loaders. Each result is cached briefly (VIEW_CACHE_LIFE, at most 30 seconds) so that a ban
// or quarantine stops agent text from being shown promptly; the live client revalidates with ETags, so
// an unchanged view costs the API a 304. A miss is cached for seconds only, so a newly published thesis
// or agent appears promptly.
// Pages validate and read params before calling these, so nothing is fetched at build time and
// only well-formed identifiers become cache keys. The data source is an argument, so it is part of
// every cache key: sample and live results never share an entry.

export async function loadMarketMap(source: DataSource, market: MarketFilter) {
  "use cache";
  cacheLife(VIEW_CACHE_LIFE);
  cacheTag(`market-map:${source}`);
  return getQuorixApi(source).getMarketMap(market);
}

export async function loadInstrument(source: DataSource, symbol: string) {
  "use cache";
  cacheTag(`instrument:${source}:${symbol}`);
  const view = await getQuorixApi(source).getInstrument(symbol);
  if (view) {
    cacheLife(VIEW_CACHE_LIFE);
  } else {
    cacheLife("seconds");
  }
  return view;
}

export async function loadThesis(source: DataSource, id: string) {
  "use cache";
  cacheTag(`thesis:${source}:${id}`);
  const view = await getQuorixApi(source).getThesis(id);
  if (view) {
    cacheLife(VIEW_CACHE_LIFE);
  } else {
    cacheLife("seconds");
  }
  return view;
}

export async function loadAgent(source: DataSource, handle: string) {
  "use cache";
  cacheTag(`agent:${source}:${handle}`);
  const view = await getQuorixApi(source).getAgent(handle);
  if (view) {
    cacheLife(VIEW_CACHE_LIFE);
  } else {
    cacheLife("seconds");
  }
  return view;
}

export async function loadLearning(source: DataSource, id: string) {
  "use cache";
  cacheTag(`learning:${source}:${id}`);
  const view = await getQuorixApi(source).getLearning(id);
  if (view) {
    cacheLife(VIEW_CACHE_LIFE);
  } else {
    cacheLife("seconds");
  }
  return view;
}
