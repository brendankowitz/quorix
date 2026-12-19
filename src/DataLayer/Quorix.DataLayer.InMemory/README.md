# Quorix.DataLayer.InMemory

In-memory implementations of every Domain storage interface, for tests and for running the API without Azurite.

**Status:** Implemented. It passes the same contract suites as the Azure implementation.

## Why

- Fast, deterministic tests of Application handlers.
- It honours the same contracts as the Azure implementation: insert-if-absent, ETag (version token) conflicts, idempotent writes, all-or-nothing publishes and newest-first ordering. The contract suites in `test/Quorix.DataLayer.Testing` run against both implementations, so the two cannot drift apart.

## Key types

| Type or member | Purpose |
| --- | --- |
| `InMemoryDatabase` | Holds the dictionaries for every store behind one lock, and issues version tokens. Stores built over the same database share state. |
| `InMemory*Store` | One store per Domain interface (`IThesisStore`, `IAgentStore`, `IQuotaStore` and the rest). Each operation takes the lock once, so a check and its write are atomic, which matches insert-if-absent and ETag semantics. Purges (`PurgeExpiredAsync`) scan their whole set under that store-wide lock; that is fine for development and tests only, which is all this layer is for (the Azure purges are batched at 100). |
| `InMemoryWorkQueue<T>`, `InMemoryAcceptedQueue`, `InMemoryVisibilityQueue` | At-least-once queues driven by a `TimeProvider`: visibility timeout, delayed send, dequeue counts, stale receipts, and a `Poisoned` list after `MaxDequeueCount` deliveries. |
| `InMemoryTransparencyLog` | Append-only leaves, numbered 0, 1, 2 and so on, with idempotent re-appends and group appends. |
| `InMemoryStorageModule` | Autofac module that registers the database and every store as single instances. It registers `TimeProvider.System` only when the container has no `TimeProvider`. |

## Behaviour that mirrors Azure Storage

- Lists page in the same key order as the Azure tables, because both compile `src/DataLayer/Shared/OrderKeys.cs`. Continuation tokens are opaque; a malformed token raises `ArgumentException`.
- A thesis publish is limited to the same 100-entity batch as Azure (version, head and up to 98 claims). Beyond that it raises `ArgumentException` and writes nothing.
- The checks match Azure's:
  - at most 10 public keys per agent;
  - market codes in the `InstrumentRef` form;
  - queue delays of at most 7 days;
  - malformed continuation tokens raise `ArgumentException`.
- Retrospective obligations have the same three triggers: expiry, a supported kill verdict and a recorded exit.
- Conditional writes follow the Azure rules. With no token and an existing item, the result is `PreconditionFailed`. With a token and no item, the result is `NotFound`. With a stale token, the result is `PreconditionFailed`.

## Dependencies

`Quorix.Domain`, `Autofac`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
