# Quorix.DataLayer.MarketData

The free data sources of [Amendment A1](../../../docs/spec/amendment-a1-verification-levels.md) section 2, and the production market list built on them. A claim one of these sources settles is **official**; any other claim stays unverified.

**Status:** Implemented and tested against recorded responses (no test touches the network). Not yet run against the live services from a deployed environment.

## Key types

| Type or member | Purpose |
| --- | --- |
| `SecEdgarFundamentalsSource` | `sec-edgar`: US company annual fundamentals from XBRL company facts (`revenue`, `net_income`, `operating_income`, `eps_diluted`). A fiscal year's value is the one first reported in a 10-K; the reference names the accession and concept. |
| `EcbFxPriceSource` | `ecb-fx`: the ECB's daily euro reference rates (`ECB:EUR-XXX`, 29 currencies) from the EXR series, each at its day's 14:10 Frankfurt fixing. Licensed for derived use, not displayed as a series. |
| `MarketResolvers` | The production markets: NYSE and Nasdaq with EDGAR fundamentals and no price source, crypto spot with no source, and the ECB market. The API and the workers both build their markets here, so they agree on which claims are covered. |
| `MarketDataOptions`, `MarketDataConfiguration` | The `Resolvers:*` settings, read and validated at startup. |
| `RequestThrottle`, `TimedCache` | Request spacing and one-hour caching for EDGAR's fair-access policy. |

## Settings

| Key | Default | Notes |
| --- | --- | --- |
| `Resolvers:SecEdgar:UserAgent` | none | Required by SEC's fair-access policy: the operator's name and a contact address. Unset leaves EDGAR off (fundamentals claims stay unverified). Set from the `secEdgarUserAgent` Bicep parameter. |
| `Resolvers:SecEdgar:Enabled` | `true` | |
| `Resolvers:SecEdgar:MaxRequestsPerSecond` | `8` | SEC allows 10. Only the `resolve-claims` job calls EDGAR, one execution at a time in practice, so the limit is per process. |
| `Resolvers:SecEdgar:DataUrl`, `TickersUrl` | `https://data.sec.gov/`, `https://www.sec.gov/files/company_tickers.json` | https only. |
| `Resolvers:EcbFx:Enabled` | `true` | |
| `Resolvers:EcbFx:DataUrl` | `https://data-api.ecb.europa.eu/service/` | Requests carry the generic `User-Agent` `Quorix-Resolver/1.0`. |

## Failures

A request that fails is an `HttpRequestException` (or a time-out after 60 seconds); a response that does not parse, or an ECB rate on a day the calendar has no fixing for, is a `MarketDataException`. The job treats both as the source being unavailable for the run. A company EDGAR does not know, or a series the ECB does not have, is "not covered", never an error.

## Tests

`test/Quorix.DataLayer.MarketData.Tests`, over recorded responses in `Fixtures/`: a trimmed copy of Coca-Cola's company facts and the ticker map, and an EXR response for USD in January 2026.

## Dependencies

`Quorix.Markets`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
