// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job: recomputes every maintained aggregate from the source rows. It refuses to start unless publishing is
/// paused (<see cref="SetPublishingPaused"/>), then clears the aggregates (track-record tallies and contribution rows,
/// direction entries, learning evidence decisions and tallies) and walks the source, page by page:
/// <list type="number">
/// <item>every thesis: applies every version's recorded verdicts to the track records, then reconciles the latest
/// version (its listing, the author's inclusion in the instrument's record, its direction entry);</item>
/// <item>every learning: records the evidence decision of each retrospective linked to it (those it was proposed from,
/// and its derived-from and contradicted-by links) under each contributor's standing now, then refreshes the saved
/// state of its own context and of every context it has evidence in.</item>
/// </list>
/// Clearing is a phase of its own, a page at a time. The position (phase, outer page, and the step inside an item a run
/// stopped in) is saved after each page and whenever a run stops, and a run stops once it has done
/// <see cref="RebuildAggregatesHandler.MaxItemsPerRun"/> units of item work or read
/// <see cref="RebuildAggregatesHandler.MaxPagesPerRun"/> storage pages, so a rerun resumes where the last stopped, inside
/// a large thesis or learning too (a step may be done twice: every step is idempotent). Once the walk completes the
/// position is cleared, so the next run starts over with a fresh clear. An item that fails on its own data, or whose
/// writes did not settle, is logged (events 3023, 3024, 3034) and counted in the finishing log line, over every execution of the rebuild (the totals are saved with the position); fix it and run the
/// rebuild again.
/// <para>
/// One execution at a time: each takes an exclusive lease (<see cref="Domain.Storage.IMaintenanceStore.TryHoldRebuildLeaseAsync"/>)
/// before it changes anything, renews it before every storage page, every unit of item work and every save of its
/// position, and releases it when it ends. While another execution holds it the run is refused
/// (<see cref="RebuildAggregatesHandler.Running"/>); an execution that loses it stops at once without writing more. The
/// lease lasts <see cref="RebuildLimits.LeaseDuration"/>, longer than the job's replica timeout
/// (<see cref="RebuildLimits.JobTimeout"/>), so it can be taken over only once the platform has stopped the execution
/// that held it: no write of an execution that lost the lease can land in another's rebuild. A crashed execution blocks
/// the next for up to that long.
/// </para>
/// <para>
/// A run belongs to one pause (<see cref="Domain.Storage.IMaintenanceStore.GetPublishingPauseAsync"/>), checked whenever the
/// lease is renewed. Once publishing is resumed the run stops with <see cref="RebuildAggregatesHandler.Resumed"/>, and a
/// position saved in an earlier pause is void: the next run clears again, as writes may have reached rows on either side of
/// it. The position stays saved until then, which also keeps the leaderboards from being computed from incomplete totals.
/// </para>
/// <para>
/// Deliberately not safe under live traffic: it deletes what writers maintain, so anything that writes the aggregates
/// while it runs may be lost or counted against a cleared row. Pause publishing first and let the accepted and
/// visibility queues drain, run it until it logs finished, then resume publishing. A live-safe rebuild can come back
/// later as its own change.
/// </para>
/// </summary>
public sealed record RebuildAggregates : IRequest<QxResult<JobRun>>;
