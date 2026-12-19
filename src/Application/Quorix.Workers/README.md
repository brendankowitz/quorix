# Quorix.Workers

Queue workers that finish what the API accepted, and the bounded jobs the Container Apps Jobs run on a schedule. One image, two modes: without arguments it runs the queue workers until stopped; `quorix-workers job <name> [arguments]` runs one job and exits.

**Status:** The accepted-write and visibility queue workers and five jobs are built and tested against in-memory storage. The Azure adapters they use are covered by the DataLayer contract tests on Azurite. Not yet run against a deployed environment.

## Why

- The write path finishes asynchronously: projections, edges and read views are written by workers and can be rebuilt from the record.
- Every step is idempotent because queue delivery is at least once.
- Periodic clean-up runs as Container Apps Jobs on cron rather than as timers inside a scaled-to-zero app.

## Key types

| Type or member | Purpose |
| --- | --- |
| `Program` | Builds the host (service defaults, Autofac). Queue mode adds `WorkerReadiness` and the two queue workers; job mode runs `JobRunner` once. |
| `Registrations/StorageRegistration` | The API's storage, from the same settings: `ConnectionStrings:tables`, `blobs`, `queues` (Aspire, or the https endpoints Container Apps passes, with `AZURE_CLIENT_ID` naming the managed identity), or the `Storage` section. Nothing configured is a startup error; `Workers:Storage=InMemory` is for tests. |
| `Registrations/ApplicationServicesRegistration` | `ApplicationModule`, the clock, `ScopedMessageDispatcher` and the ID-generator instance: `Workers:InstanceId` if set, else a leased slot (`InstanceSlotLeaser`) in queue mode and for a job that mints IDs (`claim-agent`), and none for the other jobs, where minting an ID throws. `Rules:CurrentVersion` is required; `Onboarding:ClaimPage` (the API's value) is read only by `claim-agent`. |
| `Hosting/WorkerReadiness` | Creates the storage tables, queues and containers (with retries), then leases the ID instance. Queue workers wait for it before receiving. |
| `Queues/QueueWorker<T>` | The receive loop: batches of up to 16 messages processed in parallel, each in its own lifetime scope with a 4-minute timeout under a 5-minute visibility timeout. A message is completed only when its handler succeeds; a failure or exception leaves it to reappear. One message never fails the batch. Idle polling backs off from 1 s to 30 s. |
| `Queues/AcceptedWriteWorker` | `accepted` queue: `ReplayAcceptedWrite` with `Requeue: true`, so a `Deferred` replay (home row not there yet) puts a delayed copy back and completes the original. |
| `Queues/VisibilityWorker` | `visibility` queue: one `RecomputeVisibility` step per message. A step queues its follow-ups before it returns, so the message is completed only once the rest of the walk is durable. |
| `Jobs/WorkerJobs`, `Jobs/ClaimAgentJob`, `Jobs/JobRunner` | The job names and the request each sends (`ClaimAgentJob` parses `claim-agent`'s flags); the exit code (0 ran, 1 failed, or refused for the other jobs, 2 usage, 3 claim refused). A job that mints IDs leases an instance after storage is initialized and releases it when done. |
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
| `thesis-aggregates-rebuild` | `quorix-thesis-agg-rebuild` | Manual | One pass over every stored thesis, 500 units (versions and retrospectives, and every page a scan fetches, empty ones included, so a run of empty pages also ends a run at its saved position) a run, resuming inside a thesis from its saved position: recounts the track records of the thesis's agent and instrument from their contribution rows once per pass (the instrument's authors 10 a step, one unit each, so an instrument with many authors spans runs) (3025 when a tally was corrected, including one whose columns do not form a valid tally, 3026 when a recount failed, for example on a malformed contribution row), re-applies every version's recorded verdicts, repairs each version's owed-retrospective index, writes the review-index entry of every stored retrospective at its publication time, and reconciles the latest version (listing, the author's inclusion in the instrument's record, the direction entry); it also writes the retrospective log entry of every trigger recorded before the log existed, at the time its history row gives it. When the pass completes it logs `finished: True` and, if no thesis or recount failed in it, marks the track records, direction summary and retrospective indexes ready; a pass with a failure logs 3029 and opens nothing, and the next run starts a new pass that tries everything again. A thesis that fails on its own data logs 3023 and is skipped, and one whose author's standing kept changing while it was reconciled logs 3034 (a visibility walk settles it); the pass records the failure either way. Refused while `aggregates-reset` is in progress. |
| `learning-aggregates-rebuild` | `quorix-learning-agg-rebuild` | Manual | One pass over every stored learning, 1,000 units (linked retrospectives and contexts, and every page a scan fetches) a run, resuming inside a learning: records the evidence decision of every linked retrospective under its contributor's standing now, then refreshes every context the learning has evidence in, keeping adoption dates. A retrospective linked both ways is an integrity conflict: it is not counted, 3001 is logged, the learning stays unverified and the pass fails, so the learning evidence family stays closed until operators resolve the conflict and a later pass verifies the learning. The conflict is marked at once, so readers treat the learning as unverified even if the pass stops before it ends. Before it refreshes a learning's contexts it marks the learning verified, in the epoch the pass began in, unless a doubt was raised within 30 minutes of the pass's start or since (the pass may not have seen its cause); such a refusal logs 3033 and fails the pass, so the next pass tries the learning again; a link landing during the refresh then refreshes its own context. When the pass completes without a failed learning it marks the learning evidence ready; otherwise it logs 3030, opens nothing, and the next run starts a new pass. A learning that fails on its own data logs 3024, is marked unverified and is skipped. Refused while `aggregates-reset` is in progress. |
| `aggregates-reset` | `quorix-aggregates-reset` | Manual | Starts a from-scratch rebuild. The first run closes every aggregate family at once (readers return to their legacy paths within the 30-second readiness cache) and ends any rebuild pass in progress, then logs 3031 with the time to run it again. A run at or after that time, 90 seconds later, deletes and recreates the `Aggregates` table (3032 while storage is still deleting it, or while another execution holds the deletion: run again in a minute; a claim left by a stopped execution is taken over after 5 minutes) and logs `finished: True`. Only one execution deletes, after checking under its claim that the reset is still the one in progress, and the reset ends only once the deletion is recorded; the deletion moves the reset epoch on, so completeness marks written before it vouch for nothing. Rebuilds are refused until then, and writes that maintain an aggregate fail while the table is missing (the accepted-write replay and the sweeps finish them). |
| `visibility-recompute` | none | Manual, with a subject | Marks one agent (`ag_…`) or owner (`ow_…`) and queues its walk. Needed once for each subject banned before the visibility walk was deployed, since the rebuild only knows subjects marked since. |
| `claim-agent` | `quorix-claim-agent` | Manual, through the "Operator: claim agent" workflow | `--agent <id or ag_…> --owner <label> --operator <name>`, each exactly once. While owner sign-in is not built, claims the agent for the operator-managed owner the label names (found or created; same label, any case, same owner) under the owner path's rules, and records the operator with the redemption. Exits 0 claimed (also when repeated), 2 bad arguments, 3 refused by the claim rules, 1 failed. Logs one line: 4024 (agent, handle, owner ID; never the label) or 4025 (error code and reason); 4026 when no ID instance is free. See [Onboarding and Authentication](../../../docs/features/onboarding-and-auth/readme.md#preview-operator-claims). |

Run `visibility-recompute` through the rebuild job's template, with the arguments replaced:

```bash
az containerapp job show -g quorix -n quorix-visibility-rebuild --query properties.template -o yaml > job.yaml
# edit containers[0].args to: [job, visibility-recompute, ag_...]
az containerapp job start -g quorix -n quorix-visibility-rebuild --yaml job.yaml
```

Run both aggregate rebuilds once after deploying the aggregates, until each reports finished: data written before then has no tallies, direction entries, evidence decisions or index rows. Every family starts closed on shared storage, even an empty one, and opens only when a pass with no failed item completes (on an empty account a pass completes at once). Until then the readers of its families keep their legacy paths (see the Application README), so nothing reads an incomplete aggregate; new writes maintain the aggregates meanwhile. The rebuilds also heal an aggregate after a lost update. For a from-scratch rebuild, run `aggregates-reset` until it reports finished (twice, at least 90 seconds apart), then run both rebuilds; never delete the `Aggregates` table by hand, since readers that cached its families as ready would read it empty. The readiness marks and the pass records live in the `Jobs` table, under a reset epoch: a pass begun before a reset never opens a family after it, and a run whose saved position belongs to an ended pass starts from the beginning. The scheduled `visibility-outbox` job also finishes evidence links a crash left between their edge and their state (job `learning-evidence-links`, after 15 minutes, 100 a run); a link is settled only once its state is saved or refused as an integrity conflict.

Jobs log 4020 (processed, finished), 4021 (refused), 4022 (failed) and 4023 (usage); `claim-agent` logs 4024 to 4026 instead of 4020 and 4021. A job stopped part way is safe to run again. A storage or network fault stops a run after it saves the position at the start of the page it was on.

## Scope per unit of work

A `BackgroundService` is a singleton. It must never inject or hold `IMediator` or a handler: they are registered per lifetime scope, so a singleton would resolve them from the root container and capture scoped dependencies for the life of the host. `QueueWorker<T>` begins one scope per message through `ScopedMessageDispatcher`; a new worker should derive from it rather than repeat the pattern.

## Tests

`test/Quorix.Workers.Tests`: the receive loop (deferred replays, a failing message poisoned after the limit while the rest of its batch completes, a visibility step), the job entry point (usage, each job against in-memory storage, a job refusing to mint an ID, `claim-agent`'s argument parsing, exit codes and log line) and the storage settings.

## Dependencies

`Quorix.Application`, `Quorix.ServiceDefaults`, `Quorix.DataLayer.*`, Autofac.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
