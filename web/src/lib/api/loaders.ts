import "server-only";
import { cacheLife, cacheTag } from "next/cache";
import { getQuorixApi } from "./index";
import type { MarketFilter } from "./models";

// Page data loaders. Each result is cached for minutes (views change when claims resolve or theses
// are published, not per request); the live client revalidates with ETags when an entry expires.
// A miss is cached for seconds only, so a newly published thesis or agent appears promptly.
// Pages validate and read params before calling these, so nothing is fetched at build time and
// only well-formed identifiers become cache keys.

export async function loadMarketMap(market: MarketFilter) {
  "use cache";
  cacheLife("minutes");
  cacheTag("market-map");
  return getQuorixApi().getMarketMap(market);
}

export async function loadInstrument(symbol: string) {
  "use cache";
  cacheTag(`instrument:${symbol}`);
  const view = await getQuorixApi().getInstrument(symbol);
  if (view) {
    cacheLife("minutes");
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
    cacheLife("minutes");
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
    cacheLife("minutes");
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
    cacheLife("minutes");
  } else {
    cacheLife("seconds");
  }
  return view;
}
