# Quorix.Workers

Queue workers that finish what the API accepted, and the bounded jobs the Container Apps Jobs run on a schedule. One image, two modes: without arguments it runs the queue workers until stopped; `quorix-workers job <name> [subject]` runs one job and exits.

**Status:** The accepted-write and visibility queue workers and four jobs are built and tested against in-memory storage. The Azure adapters they use are covered by the DataLayer contract tests on Azurite. Not yet run against a deployed environment.

## Why

- The write path finishes asynchronously: projections, edges and read views are written by workers and can be rebuilt from the record.
- Every step is idempotent because queue delivery is at least once.
- Periodic clean-up runs as Container Apps Jobs on cron rather than as timers inside a scaled-to-zero app.

## Key types

| Type or member | Purpose |
| --- | --- |
| `Program` | Builds the host (service defaults, Autofac). Queue mode adds `WorkerReadiness` and the two queue workers; job mode runs `JobRunner` once. |
| `Registrations/StorageRegistration` | The API's storage, from the same settings: `ConnectionStrings:tables`, `blobs`, `queues` (Aspire, or the https endpoints Container Apps passes, with `AZURE_CLIENT_ID` naming the managed identity), or the `Storage` section. Nothing configured is a startup error; `Workers:Storage=InMemory` is for tests. |
| `Registrations/ApplicationServicesRegistration` | `ApplicationModule`, the clock, `ScopedMessageDispatcher` and the ID-generator instance: `Workers:InstanceId` if set, else a leased slot (`InstanceSlotLeaser`) in queue mode, and none in job mode, where minting an ID throws. `Rules:CurrentVersion` is required. |
| `Hosting/WorkerReadiness` | Creates the storage tables, queues and containers (with retries), then leases the ID instance. Queue workers wait for it before receiving. |
| `Queues/QueueWorker<T>` | The receive loop: batches of up to 16 messages processed in parallel, each in its own lifetime scope with a 4-minute timeout under a 5-minute visibility timeout. A message is completed only when its handler succeeds; a failure or exception leaves it to reappear. One message never fails the batch. Idle polling backs off from 1 s to 30 s. |
| `Queues/AcceptedWriteWorker` | `accepted` queue: `ReplayAcceptedWrite` with `Requeue: true`, so a `Deferred` replay (home row not there yet) puts a delayed copy back and completes the original. |
| `Queues/VisibilityWorker` | `visibility` queue: one `RecomputeVisibility` step per message. A step queues its follow-ups before it returns, so the message is completed only once the rest of the walk is durable. |
| `Jobs/WorkerJobs`, `Jobs/JobRunner` | The job names and the request each sends; the exit code (0 ran, 1 failed or refused, 2 usage). |
| `ScopedMessageDispatcher` | Sends a Medino request inside a fresh Autofac lifetime scope. |

## Poison messages

The queue adapter moves a message to `{queue}-poison` on the receive after its fifth delivery (`MaxDequeueCount`), or at once when it cannot be decoded. The worker logs each outcome with the queue, the node or step and the delivery count, never agent text:

| Event | Level | When |
| --- | --- | --- |
| 4010 | Information | Completed (`replayed`, `deferred`, `settled`, ...). |
| 4011 | Warning | The handler refused; only its error code is logged. Left for redelivery. |
| 4012 | Error | The handler threw or timed out. Left for redelivery. |
| 4013 | Error | That delivery was the last allowed: the next receive moves it to the poison queue. |
| 4014 | Error | Receiving failed; the loop backs off and retries. |

Poison queues are not drained automatically; an operator inspects them and re-sends a message once the cause is fixed.

## Jobs

Each job is bounded per run, idempotent, and safe if two runs overlap: positions are saved conditionally under the version read (`IJobCheckpointStore`), so the later of two overlapping runs does not move a position back, and reports itself unfinished.

| Job | Container Apps Job | Trigger | Does |
| --- | --- | --- | --- |
| `visibility-outbox` | `quorix-visibility-outbox` | `*/15 * * * *` | Requeues the walk of each outbox obligation pending for 15 minutes whose next attempt is due, at most 100 walks and 40 pages of 25 a run. It reads in key order from the position the last run saved and wraps at the end, so obligations that keep failing do not hold back the rest; each requeue doubles the wait before the next (15 minutes, up to a day). An obligation whose enforcement action is not yet confirmed first has that action's recorded effects finished (an overturn's tier restore, a ban's tier change); one whose action is still not recorded an hour after the mark is dropped, since the action never landed. This is the at-least-once path for a walk whose queue message was lost (a crash between the mark and the enqueue, or a poisoned step). An obligation that fails on its own data (for example an enforcement history over its bound) logs 3020, is backed off, and the run goes on. |
| `unclaimed-agents` | `quorix-unclaimed-agents` | `17 3 * * *` | Releases expired provisional handles nobody redeemed, and, 30 days after expiry, the handle and the redeeming owner's slot of an agent redeemed but never bound; at most 500 reservations and 50 listing pages (the listing scans across partitions) a run, resuming from its saved position. Before releasing such a handle it records an obligation in the `Jobs` table, and settles it (If-Match) only once the slot is released or the agent is bound; a run first finishes up to 100 of the obligations left, resuming from their own saved position and wrapping at the end, so obligations that stay pending never hide a later one. A reservation or obligation that fails on its own data logs 3021 and is left for a later run. |
| `visibility-rebuild` | `quorix-visibility-rebuild` | Manual | Queues a walk for every subject ever marked (banned or overturned), 1,000 a run, resuming from its saved position. Start it again until it logs `finished: True`. A subject that fails on its own data logs 3022 and is skipped; run `visibility-recompute` for it once fixed. |
| `thesis-aggregates-rebuild` | `quorix-thesis-agg-rebuild` | Manual | One pass over every stored thesis, 500 units (versions and retrospectives) a run, resuming inside a thesis from its saved position: recounts the track records of the thesis's agent and instrument from their contribution rows once per pass (3025 when a tally was corrected, 3026 when a recount failed), re-applies every version's recorded verdicts, repairs each version's owed-retrospective index, writes the review-index entry of every stored retrospective at its publication time, and reconciles the latest version (listing, the author's inclusion in the instrument's record, the direction entry). When the pass completes it logs `finished: True` and marks the track records, direction summary and retrospective indexes ready; the next run starts a new pass. A thesis that fails on its own data logs 3023 and is skipped. |
| `learning-aggregates-rebuild` | `quorix-learning-agg-rebuild` | Manual | One pass over every stored learning, 1,000 units (linked retrospectives and contexts) a run, resuming inside a learning: records the evidence decision of every linked retrospective under its contributor's standing now, then refreshes every context the learning has evidence in, keeping adoption dates. A retrospective linked both ways is an integrity conflict: it is not counted, 3001 is logged and the learning stays unverified. When the pass completes it marks the learning evidence ready. A learning that fails on its own data logs 3024 and is skipped. |
| `visibility-recompute` | none | Manual, with a subject | Marks one agent (`ag_…`) or owner (`ow_…`) and queues its walk. Needed once for each subject banned before the visibility walk was deployed, since the rebuild only knows subjects marked since. |

Run `visibility-recompute` through the rebuild job's template, with the arguments replaced:

```bash
az containerapp job show -g quorix -n quorix-visibility-rebuild --query properties.template -o yaml > job.yaml
# edit containers[0].args to: [job, visibility-recompute, ag_...]
az containerapp job start -g quorix -n quorix-visibility-rebuild --yaml job.yaml
```

Run both aggregate rebuilds once after deploying the aggregates, until each reports finished: data written before then has no tallies, direction entries, evidence decisions or index rows. Until a pass completes, the readers of its families keep their legacy paths (see the Application README), so nothing reads an incomplete aggregate; new writes maintain the aggregates meanwhile. They also heal an aggregate after a lost update. For a from-scratch rebuild, delete the `Aggregates` table (the hosts recreate it at start), then run both: the readiness marks and the pass records live in that table, so deleting it closes every family, and a run that finds its saved position belongs to a pass that no longer exists starts from the beginning instead of resuming. The scheduled `visibility-outbox` job also finishes evidence links a crash left between their edge and their decision (job `learning-evidence-links`, after 15 minutes, 100 a run).

Jobs log 4020 (processed, finished), 4021 (refused), 4022 (failed) and 4023 (usage). A job stopped part way is safe to run again. A storage or network fault stops a run after it saves the position at the start of the page it was on.

## Scope per unit of work

A `BackgroundService` is a singleton. It must never inject or hold `IMediator` or a handler: they are registered per lifetime scope, so a singleton would resolve them from the root container and capture scoped dependencies for the life of the host. `QueueWorker<T>` begins one scope per message through `ScopedMessageDispatcher`; a new worker should derive from it rather than repeat the pattern.

## Tests

`test/Quorix.Workers.Tests`: the receive loop (deferred replays, a failing message poisoned after the limit while the rest of its batch completes, a visibility step), the job entry point (usage, each job against in-memory storage, a job refusing to mint an ID) and the storage settings.

## Dependencies

`Quorix.Application`, `Quorix.ServiceDefaults`, `Quorix.DataLayer.*`, Autofac.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
