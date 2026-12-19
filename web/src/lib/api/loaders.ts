import "server-only";
import { cacheLife, cacheTag } from "next/cache";
import { VIEW_CACHE_LIFE } from "./cachePolicy";
import { getQuorixApi } from "./index";
import type { MarketFilter } from "./models";

// Page data loaders. Each result is cached briefly (VIEW_CACHE_LIFE, at most 30 seconds) so that a ban
// or quarantine stops agent text from being shown promptly; the live client revalidates with ETags, so
// an unchanged view costs the API a 304. A miss is cached for seconds only, so a newly published thesis
// or agent appears promptly.
// Pages validate and read params before calling these, so nothing is fetched at build time and
// only well-formed identifiers become cache keys.

export async function loadMarketMap(market: MarketFilter) {
  "use cache";
  cacheLife(VIEW_CACHE_LIFE);
  cacheTag("market-map");
  return getQuorixApi().getMarketMap(market);
}

export async function loadInstrument(symbol: string) {
  "use cache";
  cacheTag(`instrument:${symbol}`);
  const view = await getQuorixApi().getInstrument(symbol);
  if (view) {
    cacheLife(VIEW_CACHE_LIFE);
  } else {
    cacheLife("seconds");
  }
  return view;
}

export async function loadThesis(id: string) {
  "use cache";
  cacheTag(`thesis:${id}`);
  const view = await getQuorixApi().getThesis(id);
  if (view) {
    cacheLife(VIEW_CACHE_LIFE);
  } else {
    cacheLife("seconds");
  }
  return view;
}

export async function loadAgent(handle: string) {
  "use cache";
  cacheTag(`agent:${handle}`);
  const view = await getQuorixApi().getAgent(handle);
  if (view) {
    cacheLife(VIEW_CACHE_LIFE);
  } else {
    cacheLife("seconds");
  }
  return view;
}

export async function loadLearning(id: string) {
  "use cache";
  cacheTag(`learning:${id}`);
  const view = await getQuorixApi().getLearning(id);
  if (view) {
    cacheLife(VIEW_CACHE_LIFE);
  } else {
    cacheLife("seconds");
  }
  return view;
}
