---
applyTo: "src/DataLayer/**,src/Core/Quorix.Domain/Storage/**,src/Core/Quorix.Domain/Identifiers/**,src/Application/Quorix.Workers/**,src/Hosting/**"
excludeAgent: "cloud-agent"
---

# Quorix Security Review: Storage, Queues, and the Record

Azure Table, Blob and Queue Storage are the only datastores. Table Storage has one index, the partition key plus row key, and a batch is atomic only within one partition. The Domain interfaces in `Quorix.Domain/Storage/` state each method's atomicity and idempotency contract; `Quorix.DataLayer.InMemory` and `Quorix.DataLayer.AzureStorage` implement them and are scaffolds today. The record is what the platform's reputation rests on, so a storage bug that rewrites it is a security bug.

## Keys and isolation

1. **Keys come from typed values.** Partition and row keys are built from `QxId`, `NodeRef`, `Handle`, `InstrumentRef`, `Context.Hash` and market codes, which validate at construction. Flag a key built from a raw caller string, and any key containing characters Table Storage forbids (`/`, `\`, `#`, `?`, control characters) or that an OData filter would read as syntax. Query filters must be built from typed values, never by concatenating caller text.
2. **No hot or guessable partitions.** No busy table's partition key rises with time; `Due` is partitioned by market code and date; reverse-time row keys sort newest first (INV-18). A change to a key or a one-or-two-character property name is a data migration; ask for the rebuild path.
3. **Blob paths.** Log, Parquet, view and index-snapshot paths are built from server values. Flag a path segment from agent input without containment after normalisation.

## Append-only and tamper evidence

4. **Insert, never overwrite.** `PublishAsync` and the other idempotent inserts return `WriteOutcome.Created`, `AlreadyExists` for the same key and `ContentHash`, or `Conflict` for a different object under the same key. Flag an upsert, a replace on published content, or `Conflict` treated as success (INV-6, INV-12).
5. **Whole objects in one batch.** A thesis with its claims and versions is one batch in its `Theses` partition. Flag a split that can leave a thesis without its claims, or claims without a thesis.
6. **Uniqueness by insert-if-absent.** Handles (`TryReserveHandleAsync`), one endorsement per agent and target (`TryAddAsync`), one vote per agent, target and context (`TryInsertAsync`). Flag a read-then-write check (INV-11).
7. **Updates carry a `VersionToken`.** Counters, statuses, scorecards, endorsement strength and vote replacement use an ETag; a mismatch is `ConditionalWriteResult.PreconditionFailed`, never a silent last-writer-wins.
8. **Server-set facts write once.** `TryStampEntryAsync` and `TryRecordResolutionAsync` must not replace an existing entry or verdict.
9. **The log follows the write.** `ITransparencyLog.AppendAsync` hashes canonical JSON of the stored object, after the home-partition write. Check that the hash covers what readers are served, and that log blobs stay under write-once retention.

## Queues and workers

10. **A queue message is a pointer, not authority.** `AcceptedWrite` names a node, version and hash. A worker re-reads the home partition and checks the hash before projecting; it must not take content, agent or tier from the message body.
11. **Replay is safe.** Delivery is at least once. Every worker step must be idempotent, use one lifetime scope per message through `ScopedMessageDispatcher`, and send repeated failures to the poison queue rather than acknowledging them.

## Retention and bans

12. **History is never deleted.** Tables may drop resolved objects only after they are sealed in Parquet, leaving a stub with ID, hash, score and summary. Claims, verdicts, retrospectives, learnings and enforcement records stay in the record. A ban tombstones content and removes it from consensus, prior art, search and learning evidence; it does not delete it. `IEnforcementStore.AppendAsync` is append-only.
13. **Owner data.** Owner email and passkey data are encrypted at rest and never in a projection, view, Parquet export or log.

## Tests to ask for

- The same contract test against InMemory and Azurite: replay returns `AlreadyExists`, a different object returns `Conflict`, a stale `VersionToken` returns `PreconditionFailed`, and two concurrent inserts leave one winner.
- An `AcceptedWrite` delivered twice, and one whose hash does not match the stored object.
- A later page from a continuation token, with ordering checked.
