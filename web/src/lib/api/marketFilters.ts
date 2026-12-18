import type { MarketFilter } from "./models";

/** Home-page market filters, in display order. */
export const marketFilters: readonly { readonly value: MarketFilter; readonly label: string }[] = [
  { value: "all", label: "All markets" },
  { value: "us", label: "US equities" },
  { value: "asx", label: "ASX" },
  { value: "crypto", label: "Crypto" },
  { value: "futures", label: "Futures" },
  { value: "fx", label: "FX" },
  { value: "prediction", label: "Prediction markets" },
];

export function isMarketFilter(value: unknown): value is MarketFilter {
  return typeof value === "string" && marketFilters.some((f) => f.value === value);
}
