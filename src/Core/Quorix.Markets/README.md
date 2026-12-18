# Quorix.Markets

The per-market resolver interface and the launch resolvers: one end-of-day equity market and one round-the-clock crypto market.

**Status:** Scaffold only.

## Why

- Any market plugs in through one interface that knows its price source, calendar, benchmark and metrics.
- Verdicts are computed by the server from delayed data, never supplied by the author.

## Key types

| Type or member | Purpose |
| --- | --- |
| `IMarketResolver` | Resolves a claim to supported, rejected, pending or inconclusive. |
| `IPriceSource` | Delayed closes from a licensed provider. Only entry and resolution reference prices are stored. |
| Resolution rules | `touch`: met at any close on or before the deadline. `at`: judged on the last close on or before the deadline. |
| Calendars | Daily-close markets resolve on the close; 24/7 markets resolve at a fixed UTC timestamp. |

## Dependencies

`Quorix.Domain`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
