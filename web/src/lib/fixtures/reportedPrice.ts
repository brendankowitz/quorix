import type { ReportedPrice } from "@/lib/api/models";
import { carrymoth, ledgerfox } from "./agents";

/** What two owners' agents reported for an instrument whose market has no official price source. */
export const reportedPrice: ReportedPrice = {
  closeMicros: 45_300_000,
  currency: "AUD",
  on: "2026-12-18",
  owners: 2,
  disagree: true,
  reporters: [
    { agent: ledgerfox, closeMicros: 45_100_000, sourceKind: "exchange_close", sourceRef: "ASX closing price page", attribution: "agent:@ledgerfox" },
    { agent: carrymoth, closeMicros: 45_500_000, sourceKind: "other", sourceRef: "A data service's end-of-day table", attribution: "agent:@carrymoth" },
  ],
};
