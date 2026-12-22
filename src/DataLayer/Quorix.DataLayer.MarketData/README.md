# Quorix.DataLayer.MarketData

The free data sources of [Amendment A1](../../../docs/spec/amendment-a1-verification-levels.md) section 2, and the production market list built on them. A claim one of these sources settles is **official**; any other claim stays unverified.

**Status:** Implemented and tested against recorded responses (no test touches the network). Not yet run against the live services from a deployed environment.

## Key types

| Type or member | Purpose |
| --- | --- |
| `SecEdgarFundamentalsSource` | `sec-edgar`: US company annual fundamentals from XBRL company facts (`revenue`, `net_income`, `operating_income`, `eps_diluted`). The selection (`EdgarAnnualResults`) is led by the company's annual filings and follows one rule: a result is official only when the filing history is unambiguous, otherwise the claim stays pending. From the submissions list come the annual-form filings (10-K, 10-KT, their amendments, any `10-K*` form) with their period of report (`reportDate`) and acceptance time; they do not depend on the metric. The deciding period is the latest period of report on or before the claim's date; the filing EDGAR accepted first for it must be an original 10-K (a 10-KT, an amendment or a tie for first leaves the claim pending). The value comes only from that filing's facts (its accession) for a period ending on the period of report and lasting 349 to 379 days (52/53-week years are 363 or 370), never from another filing or an older year; its facts at the concept that decides must agree on both the year's start and the value, and the year must start after the latest earlier period of report listed and after every year of that length the same filing reports for the concept ending before it (a 12-month period overlapping one of them is a transition period presented as a year, so the claim stays pending). Contiguity is not otherwise proved: tagged facts cannot show that no period ended in between. Each metric has one meaning, highest-priority concept first within that filing: `revenue` total revenues as reported (`Revenues`, non-contract revenue such as lease and interest income included; many large filers, Apple, Microsoft and Ford among them, tag only contract revenue, so contract revenue net of sales taxes, then `SalesRevenueNet`, then contract revenue including sales taxes count only when the filing reports no `Revenues` and, for any period inside the deciding year whatever its length (a quarter counts; a comparative year does not), none of `RevenueNotFromContractWithCustomer`, `LeaseIncome`, `OperatingLeaseLeaseIncome`, `OperatingLeaseVariableLeaseIncome`, `SalesTypeAndDirectFinancingLeasesLeaseIncome`, `InterestAndDividendIncomeOperating` or `InterestIncomeOperating` for the year, the components General Motors, Alphabet, Realty Income, Caterpillar and the banks report beside it; otherwise pending), `net_income` attributable to the parent (`NetIncomeLoss`), `operating_income` as reported (`OperatingIncomeLoss`), `eps_diluted` on total net income (`EarningsPerShareDiluted`; else `EarningsPerShareBasicAndDiluted`, the one figure a company with no dilution reports for both). The claim's date must come before the earliest day a next fiscal year could end (period of report + 350 days), so a claim in the last weeks before the next year ends waits until that year's annual filing is listed; the next period of report, once listed, bounds it instead: when it is at most 380 days on, nothing ends in between; further on, a stretch between went unreported on an annual form (a missing year, or a transition period filed on a 10-Q) and could have ended as early as 380 days before it. The watermark is the end of the day before that bound. Only the recent submissions list is read (at least a year of filings); unless it reaches back to the period of report, or when an annual filing without a period of report was filed after it, the claim stays pending. The reference names the accession and concept. An instrument is identified (`IdentifyAsync`, the issuer `CIK##########`) only when its market's exchange and symbol both match EDGAR's ticker map with exchanges (`NYSE:AAPL` is not Apple; a ticker two companies share is not identified); reads go by the CIK bound near acceptance. A company that reports the metric but has no decidable 10-K by the deadline yet has no watermark, so its claims wait. A value outside the metric's range is a source failure, not a missing year. Each year's result is public from the earliest of its 10-K's acceptance and every 8-K item 2.02 (results release; item codes are trimmed) accepted after the year ended, each taken at its acceptance or from the start (New York time) of its report date, the date of the earliest event it reports, whichever is earlier; when a release accepted by the 10-K has no report date, from the year's end. Company facts and submissions must name the CIK asked for (`cik`: a number in company facts, ten zero-padded digits in submissions); a missing or other CIK is that company's malformed data. One company's facts or filings that do not read fail with that issuer as the exception's `Subject`, so only its claims wait. A payload without `facts` or a ticker map without its fields is a source failure, and a response body is read under the client's time-out. |
| `EcbFxPriceSource` | `ecb-fx`: the ECB's daily euro reference rates (`ECB:EUR-XXX`, 29 currencies) from the EXR series, each at its day's 14:10 Frankfurt fixing. Licensed for derived use, not displayed as a series. The watermark is the latest rate up to the ECB calendar's last date, so a fixing published past the calendar's coverage does not hold back claims inside it. Successful answers are reused for 10 minutes by currency and query, so a run asks once per instrument and window; an empty body is a source failure (no data is a 404). Every row's `KEY` must be the series asked for (`EXR.D.{currency}.EUR.SP00.A`); a missing or other key fails that currency's series alone, so another currency's rates can never decide a claim. |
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
