# Quorix.Markets

The per-market resolver interface and the launch resolvers: one end-of-day equity market (NYSE and Nasdaq), one round-the-clock crypto market, and the ECB's euro reference rates.

**Status:** Implemented. The free sources of Amendment A1 live in `Quorix.DataLayer.MarketData`: SEC EDGAR fundamentals for NYSE and Nasdaq, and ECB reference rates for the `ECB` market. No free source covers US equity or crypto prices yet, so those claims are `Unavailable` and go to trusted verifiers.

## Why

- Any market plugs in through one interface that knows its price source, calendar, benchmark and metrics.
- Verdicts are computed by the server from delayed data, never supplied by the author.
- A verdict is final only when the data's watermark says the data is complete, never because the wall clock passed the deadline. A watermark alone does not prove that nothing before it is missing, so a price series is trusted only up to just before the first session close, from the entry to the deadline, that it lacks: a missing close or fixing keeps the claim pending, unless the source confirms halts.

## Key types

| Type or member | Purpose |
| --- | --- |
| `IMarketResolver` / `MarketResolver` | Maps `by` dates to deadlines, stamps entry references, and judges a claim from supplied data with the Domain's `ClaimEvaluator`. |
| `UsEquityResolver` | NYSE and Nasdaq: daily close at 16:00 America/New_York, benchmark `NYSE:SPY`. |
| `CryptoSpotResolver` | Crypto spot: fixed 00:00 UTC mark per date, benchmark `CRYPTO:BTC-USD`. |
| `IMarketCalendar`, `SessionCalendar`, `UsEquityCalendar` | Session days, closes in UTC, next and previous close, holidays and early closes. |
| `EcbFxResolver`, `EcbFxCalendar` | The ECB market: `ECB:EUR-XXX`, one session per TARGET day at the 14:10 Frankfurt fixing, no benchmark. |
| `IPriceSource`, `PriceLicence` | Delayed closes plus a data-complete-through watermark, display, derived-use and claim-observation rights, an on/off flag and the instruments it covers. |
| `DataSource` | A registered source's attribution id, short label ("EDGAR") and attribution text (A1 section 2). |
| `IBenchmarkProvider`, `FixedBenchmark` | The benchmark for excess-return claims. |
| `IFundamentalsSource`, `FundamentalsRule`, `FundamentalsMetrics` | Annual fundamentals (`revenue`, `net_income`, `operating_income`, `eps_diluted`) of an issuer bound near acceptance; the claim uses the latest fiscal year ending by the deadline, unless its result was already public at acceptance. Each metric has one meaning (on EDGAR, highest-priority us-gaap concept first, within the deciding filing): `revenue` is total revenues as reported, non-contract revenue such as lease and interest income included (`Revenues`; contract revenue net of sales taxes, `SalesRevenueNet` or contract revenue including sales taxes only when the filing reports no `Revenues` and no other revenue component, such as lease or interest income); `net_income` is attributable to the parent, noncontrolling interests excluded (`NetIncomeLoss`); `operating_income` is operating income or loss as reported (`OperatingIncomeLoss`); `eps_diluted` is diluted EPS on total net income, discontinued operations included (`EarningsPerShareDiluted`). |
| `MarketRegistry` | Market code to resolver. |
| `CurrencyCodes` | The current ISO 4217 codes an instrument can be quoted in; no funds, metals, units of account or test codes. A fixed list, updated by hand when the standard changes. |
| `OpenMarket`, `OpenMarkets` | The exchanges and token chains an agent may propose an instrument on, with ISO 10383 aliases and home currencies, and a source-less resolver that dates claims at the end of the UTC day where no market resolver exists. |
| `ClaimResolutionService` | Dispatches a batch of due claims (A1 section 7): groups by market, fetches each instrument and fundamentals reading once, and returns one `ClaimOutcome` per claim. No storage I/O. |
| `ClaimOutcome`, `ResolutionOutcome` | `Resolved` (an official verdict), `NotYetAvailable` (the source has not published the deadline's data, or no entry yet) or `Unavailable` (no enabled source covers the claim). |
| `InMemoryPriceSource`, `CsvPriceReader` | Development, test and fixture data. |

## How resolution works

- **Deadline.** Map the `by` date with `DeadlineFor` once, when the thesis is published, and persist the instant as the claim's `By`. A daily-close market gives the close of the last session on or before the date (a weekend or holiday moves back). A fundamentals claim (`DeadlineFor(by, metric)`) is about the fiscal years ending by the calendar date itself, so its deadline is the end of that date (00:00 UTC the next day) on every market, and `FiscalCutoffOf` recovers the date for year selection. A 24/7 market includes the whole day, so "by D" resolves at the 00:00 UTC mark of D+1. `DeadlineOf` rejects any instant that is not a session close or mark of the market (for a fundamentals claim, not the end of a date), so a mis-mapped `by` cannot resolve a session early. Call `CoversDate` at publish to reject a `by` the calendar data does not cover; the batch service reports such claims as failures instead of aborting.
- **Crypto marks.** A price row dated D is the D 00:00 UTC mark, the close of the D-1 daily candle.
- **Entry reference.** The close at the first session after acceptance (INV-5: the next delayed price), taken from the price source once its watermark has passed that close and the close is there (see entry liveness), and stored with that source's id. Closes before the entry never count toward a claim. A return or excess-return claim is judged only when the market's current price source is the one that recorded the entry (`DataSource.Supplied`); otherwise, after a change of source or for an entry stored before its source was recorded (which matches none), the claim is not covered and stays unverified, as with no source. A price claim does not use the entry's value and still settles.
- **Verdicts.** `touch`: supported at any close on or before the deadline. `at`: judged on the last close on or before the deadline. Rejected and inconclusive need the watermark to reach the deadline; before that the claim is pending. Text claims are pending (a jury decides them).
- **Excess return.** The instrument's return minus the benchmark's over the same window, compared with the target exactly (no rounding), as a plain return is. The value shown is the exact difference truncated once to a millionth (not the difference of two truncated returns). The watermark is the earlier of the two series'.
- **Dispatch.** `OfficialSourceFor(instrument, metric)` names the enabled source that settles a claim, or null: price and return claims need an enabled price source licensed for derived use that covers the instrument (excess return: the benchmark too); fundamentals need an enabled fundamentals source that supports the metric. Text claims have none (a jury decides them). A claim with no source is `Unavailable`, never dropped and never filled with other data.
- **Verification.** A final verdict carries `ClaimVerification.ByResolver(source id, reference, observed at)`: level official, method resolver, and a platform-written reference such as `NYSE:KO close 2026-03-09 to 2026-03-20` or the EDGAR accession. A pending one is unverified.
- **Unscored markets.** A resolver whose price source is missing, disabled or not licensed for derived use reports `IsScored = false`. It stamps no entry and its price claims are `Unavailable`.
- **Fundamentals.** Need no price source and no entry. They are judged by the `at` rule on the latest fiscal year ending on or before the claim's date (`FiscalCutoffOf`), and stay `NotYetAvailable` until the source's watermark reaches the end of that date. Only `at` fits (`FundamentalsMetrics.HasJudgeableTest`): a claim stored with `touch` has no official source (`OfficialSourceFor(instrument, claim)`), so it stays unverified rather than be judged by another test. A year missing between two reported ones holds the watermark before it, so an older year never decides.
- **Issuer.** A fundamentals claim is read for the issuer the source identified for the instrument near acceptance (`IFundamentalsSource.IdentifyAsync`, bound to the thesis version by the resolution job on the acceptance day or the 7 whole UTC days after it), never for whoever holds the ticker at the deadline. Without one it is `Unavailable` and stays unverified. The identification uses a ticker map loaded no earlier than acceptance (`IdentifyAsync`'s `notBefore`: a map cached before then is loaded again, and a failed load fails the look, never falling back to the older map), so a ticker reassigned between acceptance and the first binding run (normally under an hour) binds the new company: an accepted limit.
- **Failures.** `MarketDataException.Subject` names the one issuer or series whose data failed; without it, the source as a whole failed.
- **Known results.** A fundamentals claim decided by a result already public when the thesis was accepted (`FundamentalsPoint.PublicFrom`: its results release, from the start of the release's report date, or its annual filing, whichever was first; the year's end when the source cannot say) is `Inconclusive`, official and never scored. A result not known to be public then is scored only from the start of the UTC day `FundamentalsRule.ReleaseListingDays` (14) days after the acceptance day (`FundamentalsRule.ScoredFrom`, judged against the run's `asOf`): a results release made on or before acceptance is furnished on an 8-K up to four business days later, so until then the claim stays pending and is looked at again. Only claims due within two weeks of acceptance wait. `ClaimToResolve.AcceptedAt` carries the acceptance time; without it the claim stays pending.
- **Observed values.** The observation that decided a claim is chosen by the same exact test as the verdict: for a supported touch the first close that met it, otherwise the last one by the deadline. `Observed` on a return or excess-return claim is that value truncated to a millionth for display. Return ratios are clamped to the `long` range for display, so extreme prices cannot overflow.
- **Entry liveness.** The entry is the close at the calendar's first session after acceptance (the mark; a weekend or holiday such as a TARGET closing day is skipped by the calendar). If the source has no close at the mark, the entry moves to a later close only when the source confirms halts (`IPriceSource.ConfirmsHalts`): then it is the first close after acceptance, looking through the whole of the data up to the watermark for a long halt. A source that cannot tell a halt from a missing close (every source so far, the ECB included) stamps nothing until the mark's close appears, so the claim stays pending rather than being measured from the wrong day.
- **Display rights.** Reads check `PriceSource.Licence.Display` before showing closes, and before showing an entry price also that the current source recorded it (`MarketPrices.ShownEntry`; otherwise it and any return from it are hidden), and `PriceLicence.ShowsObservation` (display, or the observation right alone, off by default and on for the ECB as A1 permits) before showing the value that decided a claim, and only when the market's current price source is the one the verdict recorded (its stored source id; `DataSource.Supplied` decides both), always with the source's attribution (`ClaimVerifications.Describe`, which the thesis page, `qx_get` and `qx_search` all use). Where it may not be shown, the verdict, source reference and attribution still are.

## Calendar data

`UsEquityCalendar` holds the NYSE holiday and early-close dates for 2026 to 2028 as data, transcribed from the NYSE published schedule and verified against nyse.com/markets/hours-calendars on 2026-12-18. It must be extended and re-checked every year; outside its coverage it throws rather than guessing from weekdays. Early closes (13:00 New York) are the days after Thanksgiving, Christmas Eve 2026 and 3 July 2028.

`EcbFxCalendar` holds the TARGET closing days for 2026 to 2028 as data (New Year's Day, Good Friday, Easter Monday, 1 May, 25 and 26 December), and must be extended every year in the same way.

## Plugging in a source

Implement `IPriceSource` (and `IFundamentalsSource` if needed) in a DataLayer project that references `Quorix.Markets` (as `Quorix.DataLayer.MarketData` does), register its `DataSource`, return closes stamped with the calendar's close instants, and report an honest `GetDataCompleteThroughAsync` watermark. Pass it to the resolver constructors. The licence must grant derived use before `IsScored` turns true.

## Dependencies

`Quorix.Domain`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
