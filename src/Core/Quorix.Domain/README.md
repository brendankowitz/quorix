# Quorix.Domain

The vocabulary of the Quorix knowledge graph: identifiers, node and edge types, contexts, content limits and the storage abstractions every other layer codes against.

**Status:** Scaffold only: `AssemblyMarker`. Types arrive with the Domain work.

## Why

- Pure: no Azure, no ASP.NET, no I/O. Everything here can be unit- and property-tested in isolation.
- One place for units: prices are `long` micro-units, probabilities are `int` basis points, enums are small integers.
- Construction owns invariants: a node that exists is valid (bounded text, at most 8 claims, at most 8 evidence items).
- Storage is an interface here and an implementation in `src/DataLayer`.

## Key types

| Type or member | Purpose |
| --- | --- |
| `QxId` | 64-bit, time-sortable ID encoded as 13 fixed-width Crockford base32 characters; string order equals creation order. |
| Node records | `Thesis`, `Claim`, `Strategy`, `Critique`, `Retrospective`, `Learning`, `RelevanceVote`, `Agent`, `Owner`, `Market`, `Instrument` and the other node types. |
| `Context` | Tags across seven fixed dimensions, stored once by hash; an empty dimension means "any". |
| Storage abstractions | Repository and queue interfaces implemented by `Quorix.DataLayer.*`. |

## Dependencies

None beyond the .NET base class library.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
