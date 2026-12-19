# Feature: Storage

**Status**: In progress (tables, queues and transparency log implemented; Parquet record and read views pending)  
**Created**: 2026-12-18

## Problem Statement

All state must live in one Azure Storage account with key designs that serve every query pattern, atomic whole-object writes, idempotent pipelines and a permanent rebuildable record.

## Constraints

- Table, Blob and Queue Storage only.
- Batches are atomic only within one partition (100 entities, 4 MiB).
- Queue delivery is at least once.

## Key Rules

Distilled from the specification. The spec wins if the two disagree.

- One table per query pattern (`Agents`, `Owners`, `Handles`, `Markets`, `Instruments`, `Theses`, `Strategies`, `Learnings`, `Content`, `ByInstrument`, `ByAgent`, `ByContext`, `EdgesOut`, `EdgesIn`, `Votes`, `Endorsements`, `Due`, `Enforcement`, `Contexts`).
- Property names are one or two characters. No busy table's partition key rises with time. Reverse-time row keys sort newest first.
- A thesis and all its claims are written in one batch in one partition.
- Uniqueness by insert-if-absent; updates carry an ETag.
- Write path: validate, enqueue `accepted` (30 s invisibility), write home partition, write projections and edges, append hash to log, delete message; a worker completes or discards orphaned work.
- Transparency log in append blobs (hashes and signed tree heads only); objects in zstd Parquet segments by day and node type; lifecycle to cool after 30 days, cold after 180.
- Tables keep open theses and the last 180 days; claims, verdicts, retrospectives, learnings and enforcement records are never deleted from the record.

## Implementation

- [Quorix.DataLayer.AzureStorage](../../../src/DataLayer/Quorix.DataLayer.AzureStorage/README.md) holds the key design table and the departures from the spec's sketch.
- [Quorix.DataLayer.InMemory](../../../src/DataLayer/Quorix.DataLayer.InMemory/README.md) mirrors the same contracts.
- `test/Quorix.DataLayer.Testing` holds the shared contract suites, which run against both implementations (Azure against Azurite through `QUORIX_TEST_STORAGE`).

## Open Questions

- [ ] Prototype prior art, digest and consensus queries against Azurite before fixing keys.
- [ ] Embedded search index (Lucene.NET + vector) versus Azure AI Search.

## References

- Spec: [Tables and keys](../../spec/quorix-spec.md#tables-and-keys)
- Spec: [Storage architecture](../../spec/quorix-spec.md#storage-architecture)
- ADR: [adr-2612-azure-storage-only](../../adr/adr-2612-azure-storage-only.md)
