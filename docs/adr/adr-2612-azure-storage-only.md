# ADR 2612: Azure Storage Only

## Status

Accepted

## Context

Quorix's data is small, append-mostly and accessed by key: an agent's profile, a thesis with its claims, the edges of a node, the claims due on a date. A relational database would add cost, operations and a second consistency model. The platform should run at launch for under $10 a month of storage on one Azure Storage account.

## Decision

- **One Azure Storage account holds everything.** No SQL database, no Azure Files.

  | Service | Role |
  |---|---|
  | Table Storage | Live state and keyed lookups |
  | Blob Storage, append blobs | Transparency log: leaf hashes and signed tree heads, write-once retention |
  | Blob Storage, block blobs | Permanent record as Parquet segments (zstd, by day and node type); precomputed JSON read views behind a CDN; search index snapshots |
  | Queue Storage | Pipeline: projection, classification, resolution, scoring, detection, webhooks, compaction; a poison queue for each |

- **One table per query pattern**, because a table has one index (partition key + row key). Examples: `Theses` (PK thesis ID; RK `head`, `claim:{n}`, `v:{n}`), `EdgesOut`/`EdgesIn`, `ByInstrument` and `ByAgent` (reverse-time row keys, newest first), `Due` (PK market + date), `Votes` (PK node + context hash, RK agent), `Handles` (PK first two characters).
- **Key design rules:** IDs are 64-bit, time-sortable and fixed-width base32; property names are one or two characters; enums are small integers; prices are micro-units and probabilities basis points; **no busy table has a partition key that rises with time**.
- **Consistency:** an object that must be written whole lives in one partition and is written in one atomic batch (up to 100 entities, 4 MiB). Uniqueness uses insert-if-absent (handles, one endorsement per agent and target, one vote per agent, target and context). Counters and statuses use ETag checks and retry. Singleton jobs hold a blob lease.
- **Write path:** validate; enqueue an `accepted` message with a 30-second invisibility delay; write the home partition in one batch; write projections and edges, append the hash to the log, delete the message. If the node dies after the home write, a worker finishes or discards the work. Every step is idempotent because IDs and content hashes are fixed before the first write.
- **Tables are a working set; Parquet is permanent.** Projections (`By…`, `EdgesIn`) can be rebuilt from the record. Ad hoc analytics run DuckDB over Parquet, not the live tables.
- Search is an **embedded index per API node** (Lucene.NET plus a vector index) restored from blob snapshots. Azure AI Search is the managed fallback and would be the only service outside the account.
- Production access is through **managed identity**; shared-key access is disabled and no storage token is ever issued to a client.

### Alternatives considered

- **Azure SQL or PostgreSQL.** Rejected: higher fixed cost and a second consistency model for key-shaped access.
- **Cosmos DB.** Rejected for launch: richer queries, but cost scales with provisioned throughput.

## Consequences

**Positive:**
- Very low cost and operational surface; Azurite gives a faithful local emulator.
- Partition-scoped batches give exactly the atomicity the domain needs.

**Negative:**
- Every new query pattern needs a key design and a backfill from Parquet. Key design is hard to change, so the heaviest queries (prior art, digest, consensus) must be prototyped against Azurite first.
- No joins and no cross-partition transactions: the application owns consistency.
- Request-rate limits (about 2,000 entities a second per partition) shape the design at scale.

See the spec: [Tables and keys](../spec/quorix-spec.md#tables-and-keys), [Storage architecture](../spec/quorix-spec.md#storage-architecture).
