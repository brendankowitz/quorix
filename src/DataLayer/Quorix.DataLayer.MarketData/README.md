# Quorix.DataLayer.MarketData

The free data sources of [Amendment A1](../../../docs/spec/amendment-a1-verification-levels.md) section 2, and the production market list built on them. A claim one of these sources settles is **official**; any other claim stays unverified.

**Status:** Implemented and tested against recorded responses (no test touches the network). Not yet run against the live services from a deployed environment.

## Key types

| Type or member | Purpose |
| --- | --- |
| `SecEdgarFundamentalsSource` | `sec-edgar`: US company annual fundamentals from XBRL company facts (`revenue`, `net_income`, `operating_income`, `eps_diluted`). The selection (`EdgarAnnualResults`) follows one rule: a result is official only when the filing history is unambiguous, otherwise the claim stays pending. A fiscal year is an `FY` fact of 349 to 379 days (52/53-week years are 363 or 370; no other tolerance) from a 10-K or 10-K/A; a 10-KT transition report never counts as one. Each metric has one meaning, highest-priority concept first within the deciding filing: `revenue` total revenues as reported (`Revenues`, non-contract revenue such as lease and interest income included; else contract revenue net of sales taxes, `SalesRevenueNet`, contract revenue including sales taxes), `net_income` attributable to the parent (`NetIncomeLoss`), `operating_income` as reported (`OperatingIncomeLoss`), `eps_diluted` on total net income (`EarningsPerShareDiluted`; else `EarningsPerShareBasicAndDiluted`, the one figure a company with no dilution reports for both). The filing that reported the year first decides: by filing date, then, for filings of the same date (an original and a same-day 10-K/A), by EDGAR's acceptance time from the submissions list; an order the list cannot give (a filing not listed, equal times) leaves the year ambiguous. Concept priority applies only within that one filing, and disagreeing values or starts leave the year ambiguous too. The deciding year is the last ending by the deadline; it must not overlap another annual period. From it the chain walks while each next year starts the day after the last ended, and stops at a gap, an overlap or a short period (a non-annual period from a 10-K starting the day after a year, without an annual year of its own beside it). The watermark is the end of the day before the earliest day an unreported period could end: year end + 350 days, or sooner at a gap (the day before the next year starts), a short period (its end) or an overlap (the year's own end); and never past the end of any reported transition period (from a 10-KT, or first reported on one, even when a later 10-K repeats it as a year) that ends after the deciding year, wherever it starts. "First" uses the same order that picks the deciding filing: a 10-K accepted before a same-day 10-KT of the period makes it a year; when that order is unknown the period is ambiguous, decides nothing and bounds the watermark like a transition. The reference names the accession and concept. An instrument is identified (`IdentifyAsync`, the issuer `CIK##########`) only when its market's exchange and symbol both match EDGAR's ticker map with exchanges (`NYSE:AAPL` is not Apple; a ticker two companies share is not identified); reads go by the CIK bound near acceptance. A company that reports the metric but has no unambiguous 10-K year by the deadline yet has no watermark, so its claims wait. A value outside the metric's range is a source failure, not a missing year. Each year's result is public from the earliest of its 10-K's acceptance and every 8-K item 2.02 (results release) accepted after the year ended, each taken at its acceptance or from the start (New York time) of its report date, the date of the earliest event it reports, whichever is earlier, from the submissions list; when the list does not reach back that far or does not name the 10-K, or a release accepted by the 10-K has no report date, from the year's end. One company's facts or filings that do not read fail with that issuer as the exception's `Subject`, so only its claims wait. A payload without `facts` or a ticker map without its fields is a source failure, and a response body is read under the client's time-out. |
| `EcbFxPriceSource` | `ecb-fx`: the ECB's daily euro reference rates (`ECB:EUR-XXX`, 29 currencies) from the EXR series, each at its day's 14:10 Frankfurt fixing. Licensed for derived use, not displayed as a series. Successful answers are reused for 10 minutes by currency and query, so a run asks once per instrument and window; an empty body is a source failure (no data is a 404). |
| `MarketResolvers` | The production markets: NYSE and Nasdaq with EDGAR fundamentals and no price source, crypto spot with no source, and the ECB market. The API and the workers both build their markets here, so they agree on which claims are covered. |
| `MarketDataOptions`, `MarketDataConfiguration` | The `Resolvers:*` settings, read and validated at startup. |
| `RequestThrottle`, `TimedCache` | Request spacing and one-hour caching for EDGAR's fair-access policy. |

## Settings

| Key | Default | Notes |
| --- | --- | --- |
| `Resolvers:SecEdgar:UserAgent` | none | Required by SEC's fair-access policy: the operator's name and a contact address. Unset leaves EDGAR off (fundamentals claims stay unverified). Set from the `secEdgarUserAgent` Bicep parameter. |
| `Resolvers:SecEdgar:Enabled` | `true` | |
| `Resolvers:SecEdgar:MaxRequestsPerSecond` | `8` | 1 to 10; SEC allows 10, and a value outside is refused at startup. Only the `resolve-claims` job calls EDGAR, and its runs hold an exclusive lease, so one process is the only client and the limit is per process. |
| `Resolvers:SecEdgar:DataUrl`, `TickersUrl` | `https://data.sec.gov/`, `https://www.sec.gov/files/company_tickers_exchange.json` | https only. |
| `Resolvers:EcbFx:Enabled` | `true` | |
| `Resolvers:EcbFx:DataUrl` | `https://data-api.ecb.europa.eu/service/` | Requests carry the generic `User-Agent` `Quorix-Resolver/1.0`. |

## Failures

A request that fails is an `HttpRequestException` (or a time-out after 60 seconds); a response that does not parse, or an ECB rate on a day the calendar has no fixing for, is a `MarketDataException`. The job treats a failed request, or a `MarketDataException` without a `Subject` (the ticker map), as the source being unavailable for the run, in every market it serves; one with a `Subject` (one company's facts or filings, one currency's series) holds back only that subject's claims. A company EDGAR does not know, or a series the ECB does not have, is "not covered", never an error.

## Tests

`test/Quorix.DataLayer.MarketData.Tests`, over recorded responses in `Fixtures/`: a trimmed copy of Coca-Cola's company facts, its submissions list (2024 on) and the ticker map, and an EXR response for USD in January 2026.

## Dependencies

`Quorix.Markets`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
