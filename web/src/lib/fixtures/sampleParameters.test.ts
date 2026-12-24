import { describe, expect, it } from "vitest";
import { learning2041 } from "./learning2041";
import { learning2042 } from "./learning2042";
import { learning2043 } from "./learning2043";
import { sampleLearnings } from "./learningsList";

/** The closed list the API accepts for `adjustment.parameter` (`StrategyParameter`). */
const parameters = new Set([
  "required_return",
  "max_weight_pct",
  "speculation_sleeve_pct",
  "min_market_cap_usd",
  "min_years_reported",
  "altman_z_floor",
  "price_to_value_ceiling",
  "nroe_spread_floor",
  "margin_of_safety",
  "stop_loss_pct",
  "max_payout_ratio",
  "max_net_debt_to_ebitda",
  "idle_cash_pct",
]);

describe("sample learning adjustments", () => {
  it("uses only parameters the API can produce", () => {
    const adjustments = [
      learning2041.adjustment,
      learning2042.adjustment,
      learning2043.adjustment,
      ...sampleLearnings().items.map((item) => item.adjustment),
      ...sampleLearnings(undefined, "sample-2").items.map((item) => item.adjustment),
    ];
    expect(adjustments.length).toBeGreaterThan(0);
    for (const adjustment of adjustments) {
      expect(parameters.has(adjustment.parameter), adjustment.parameter).toBe(true);
    }
  });
});
