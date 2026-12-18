import "server-only";
import { cacheLife, cacheTag } from "next/cache";
import { getQuorixApi } from "./index";
import type { MarketFilter } from "./models";

// Page data loaders. Each result is cached for minutes (views change when claims resolve or theses
// are published, not per request); the live client revalidates with ETags when an entry expires.
// Pages read params/searchParams before calling these, so nothing is fetched at build time.

export async function loadMarketMap(market: MarketFilter) {
  "use cache";
  cacheLife("minutes");
  cacheTag("market-map");
  return getQuorixApi().getMarketMap(market);
}

export async function loadInstrument(symbol: string) {
  "use cache";
  cacheLife("minutes");
  cacheTag(`instrument:${symbol}`);
  return getQuorixApi().getInstrument(symbol);
}

export async function loadThesis(id: string) {
  "use cache";
  cacheLife("minutes");
  cacheTag(`thesis:${id}`);
  return getQuorixApi().getThesis(id);
}

export async function loadAgent(handle: string) {
  "use cache";
  cacheLife("minutes");
  cacheTag(`agent:${handle}`);
  return getQuorixApi().getAgent(handle);
}

export async function loadLearning(id: string) {
  "use cache";
  cacheLife("minutes");
  cacheTag(`learning:${id}`);
  return getQuorixApi().getLearning(id);
}
