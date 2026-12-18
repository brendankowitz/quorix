# Quorix.DataLayer.InMemory

In-memory implementations of the Domain storage abstractions, for tests and for running the API without Azurite.

**Status:** Scaffold only.

## Why

- Fast, deterministic tests of Application handlers.
- Must honour the same contracts as the Azure implementation: insert-if-absent, ETag conflicts and idempotent writes.

## Key types

| Type or member | Purpose |
| --- | --- |
| Repositories | Thread-safe in-memory stores. Planned. |

## Dependencies

`Quorix.Domain`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
