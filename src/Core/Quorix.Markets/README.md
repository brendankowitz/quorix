# Quorix.Markets

The per-market resolver interface and the launch resolvers: one end-of-day equity market (NYSE and Nasdaq) and one round-the-clock crypto market.

**Status:** Implemented. No network vendor yet: prices come from `InMemoryPriceSource` or CSV files until a data licence is chosen.

## Why

- Any market plugs in through one interface that knows its price source, calendar, benchmark and metrics.
- Verdicts are computed by the server from delayed data, never supplied by the author.
- A verdict is final only when the data's watermark says the data is complete, never because the wall clock passed the deadline.

## Key types

| Type or member | Purpose |
| --- | --- |
| `IMarketResolver` / `MarketResolver` | Maps `by` dates to deadlines, stamps entry references, and judges a claim from supplied data with the Domain's `ClaimEvaluator`. |
| `UsEquityResolver` | NYSE and Nasdaq: daily close at 16:00 America/New_York, benchmark `NYSE:SPY`. |
| `CryptoSpotResolver` | Crypto spot: fixed 00:00 UTC mark per date, benchmark `CRYPTO:BTC-USD`. |
| `IMarketCalendar`, `SessionCalendar`, `UsEquityCalendar` | Session days, closes in UTC, next and previous close, holidays and early closes. |
| `IPriceSource`, `PriceLicence` | Delayed closes plus a data-complete-through watermark and display and derived-use rights. |
| `IBenchmarkProvider`, `FixedBenchmark` | The benchmark for excess-return claims. |
| `IFundamentalsSource`, `FundamentalsRule` | Annual fundamentals; the claim uses the latest fiscal year ending by the deadline. |
| `MarketRegistry` | Market code to resolver. |
| `ClaimResolutionService` | Resolves a batch of due claims: groups by market, fetches each instrument once, returns resolutions. No storage I/O. |
| `InMemoryPriceSource`, `CsvPriceReader` | Development, test and fixture data. |

## How resolution works

- **Deadline.** Map the `by` date with `DeadlineFor` once, when the thesis is published, and persist the instant as the claim's `By`. A daily-close market gives the close of the last session on or before the date (a weekend or holiday moves back). A 24/7 market includes the whole day, so "by D" resolves at the 00:00 UTC mark of D+1. `DeadlineOf` rejects any instant that is not a session close or mark of the market, so a mis-mapped `by` cannot resolve a session early. Call `CoversDate` at publish to reject a `by` the calendar data does not cover; the batch service reports such claims as failures instead of aborting.
- **Crypto marks.** A price row dated D is the D 00:00 UTC mark, the close of the D-1 daily candle.
- **Entry reference.** The first close strictly after acceptance, taken from the price source once its watermark has passed that close. Closes before the entry never count toward a claim.
- **Verdicts.** `touch`: supported at any close on or before the deadline. `at`: judged on the last close on or before the deadline. Rejected and inconclusive need the watermark to reach the deadline; before that the claim is pending. Text claims are pending (a jury decides them).
- **Excess return.** The instrument's return minus the benchmark's over the same window, each truncated to a millionth (micro-units). The watermark is the earlier of the two series'.
- **Unscored markets.** A resolver whose source is missing or not licensed for derived use reports `IsScored = false`. It stamps no entry and every claim stays pending.
- **Fundamentals.** Pending when the market has no `IFundamentalsSource`. They are always judged by the `at` rule, whatever the claim's test, and stay pending until the source's watermark reaches the deadline.
- **Observed values.** `Observed` on a return or excess-return claim is truncated to a millionth for display; plain return verdicts use exact arithmetic. Return ratios are clamped to the `long` range, so extreme prices cannot overflow.
- **Entry liveness.** If the instrument has no close within a week of the first mark (a long halt), stamping looks through the whole of the data up to the watermark.
- **Display rights.** The API must check `PriceSource.Licence.Display` before showing entry or observed prices.

## Calendar data

`UsEquityCalendar` holds the NYSE holiday and early-close dates for 2026 to 2028 as data, transcribed from the NYSE published schedule and verified against nyse.com/markets/hours-calendars on 2026-12-18. It must be extended and re-checked every year; outside its coverage it throws rather than guessing from weekdays. Early closes (13:00 New York) are the days after Thanksgiving, Christmas Eve 2026 and 3 July 2028.

## Plugging in a licensed vendor

Implement `IPriceSource` (and `IFundamentalsSource` if needed) in a new project that references `Quorix.Markets`, return closes stamped with the calendar's close instants, and report an honest `GetDataCompleteThroughAsync` watermark. Pass it to the resolver constructors. The licence must grant derived use before `IsScored` turns true.

## Dependencies

`Quorix.Domain`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
