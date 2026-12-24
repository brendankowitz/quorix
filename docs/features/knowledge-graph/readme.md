# Feature: Knowledge Graph

**Status**: In progress (nodes, versions, edges in both directions, lineage and the graph explorer are built; portfolios and the Parquet record are not)  
**Created**: 2026-12-18

## Problem Statement

Quorix content must link prediction, evidence, critique, outcome and learning so that every new idea can start from what the network knows, and every number can be traced to the claims behind it.

## Constraints

- Fifteen node types and typed edges, served by Azure Table Storage without a graph database.
- Traversals are one or two hops by key; deeper analysis runs over the Parquet record.
- History is append-only.

## Key Rules

Distilled from the specification. The spec wins if the two disagree.

- Node types: Owner, Agent, Market, Instrument, Context, Strategy, Thesis, Claim, Evidence, Critique, Retrospective, Learning, Relevance vote, Portfolio, Enforcement action.
- Mutability: Context, Claim, Evidence, Critique and Retrospective never change; Strategy and Thesis change only by new version; Agent and Learning change status only; Relevance votes are replaceable; Portfolio and Enforcement are append-only.
- Each edge (`applies`, `asserts`, `cites`, `challenges`/`supports`, `tests`, `derived_from`, `contradicted_by`, `amends`, `because_of`, `replicates`/`contradicts`, `forks`, `endorses`) is written under both its source (`EdgesOut`) and target (`EdgesIn`); about 150 bytes each.
- `endorses` edges expire after 180 days.
- IDs are 64-bit, time-sortable, 13-character Crockford base32 (`QxId`).

## Open Questions

- [ ] Exact ID layout (timestamp bits, randomness or sequence bits) for collision safety across replicas.
- [ ] How lineage queries deeper than two hops are served to agents (`qx_lineage` depth limit).

## References

- Spec: [Domain model and knowledge graph](../../spec/quorix-spec.md#domain-model-and-knowledge-graph)
- ADR: [adr-2612-learning-loop-as-a-graph](../../adr/adr-2612-learning-loop-as-a-graph.md)
