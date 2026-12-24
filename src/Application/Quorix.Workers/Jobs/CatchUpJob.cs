// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Workers.Jobs;

/// <summary>
/// Runs each rebuild that a deployment needs once, so no operator has to start it: the lists and indexes that did not
/// hold what was stored before they existed. Only rebuilds that are safe while the platform is in use are here. It runs
/// on a schedule, and only looks at one row per rebuild when all of them are done.
/// </summary>
/// <remarks>
/// A rebuild is due when its <see cref="Rebuild.Revision"/> is above the last one finished, and starts only after the
/// deployment confirmed (<see cref="ConfirmAsync"/>) that the API and the workers of the version before are gone: a
/// rollout that stalled leaves it waiting. It then makes two passes, each from the beginning. The first starts at once and
/// lists what was stored before the deployment. The second starts <see cref="Settling"/> after the confirmation, when no
/// job of the version before can still store an item without the new rows, and only it finishes the revision.
/// A pass goes on in bounded steps until it is finished or this run's <see cref="Budget"/> is used; the next run goes on,
/// starting with the rebuild after the one tried last, so one that is slow or keeps failing never holds back the others.
/// Two runs that overlap are as safe as the rebuilds themselves.
/// </remarks>
public sealed partial class CatchUpJob(IJobCheckpointStore checkpoints, ScopedMessageDispatcher dispatcher, TimeProvider timeProvider, ILogger<CatchUpJob> logger)
{
    /// <summary>
    /// How long after the confirmed rollout the second pass starts: longer than a job of the version before can run, with
    /// its replica timeout of 30 minutes and its one retry.
    /// </summary>
    public static readonly TimeSpan Settling = TimeSpan.FromMinutes(65);

    /// <summary>How long a run starts new steps for; the job's replica timeout leaves the last one time to end.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The rebuilds, the most urgent first. To have one run again after a deployment (new word rules, a new column), raise
    /// its revision; to add one, give it revision 1.
    /// </summary>
    public static IReadOnlyList<Rebuild> Rebuilds { get; } =
    [
        // First: an action listed after its own week keeps its details withheld for good.
        new(WorkerJobs.EnforcementListRebuild, RebuildEnforcementListHandler.Job, 1),
        new(WorkerJobs.ReportCasesRebuild, RebuildReportCasesHandler.Job, 1),
        new(WorkerJobs.OpenAppealsRebuild, RebuildOpenAppealsHandler.Job, 1),
        new(WorkerJobs.QuarantinePointerRebuild, RebuildQuarantinePointersHandler.Job, 1),
        new(WorkerJobs.SearchIndexRebuild, RebuildSearchIndexHandler.Job, 1),
        new(WorkerJobs.AgentListRebuild, RebuildAgentListHandler.Job, 1),
        new(WorkerJobs.StrategyListRebuild, RebuildStrategyListHandler.Job, 1),
        new(WorkerJobs.LearningListRebuild, RebuildLearningListHandler.Job, 1),
    ];

    /// <summary>The name of the row that keeps how far a rebuild's catch-up is.</summary>
    public static string StateRow(string job) => $"{WorkerJobs.CatchUp}-{job}";

    /// <summary>The row that keeps the rebuild tried last.</summary>
    public const string LastRow = $"{WorkerJobs.CatchUp}-last";

    /// <summary>
    /// Records that the API and the workers of this version replaced the ones before, which makes every rebuild of a new
    /// revision due. The deploy workflow calls it, after it checked that. Safe to repeat.
    /// </summary>
    /// <returns>False when a rebuild's state changed at the same time; the call has to be repeated then.</returns>
    public async Task<bool> ConfirmAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        bool confirmed = true;
        foreach (Rebuild rebuild in Rebuilds)
        {
            Versioned<string?>? saved = await checkpoints.GetAsync(StateRow(rebuild.Job), cancellationToken);
            if (State.Parse(saved?.Value) is not { } state || state.Revision < rebuild.Revision)
            {
                confirmed &= await SaveAsync(rebuild, Phase.Confirmed, now, saved?.Version, cancellationToken) is not null;
            }
        }

        return confirmed;
    }

    /// <summary>Runs what is due.</summary>
    /// <returns>What was processed and whether nothing is due any more, and whether every step that ran succeeded.</returns>
    public async Task<(JobRun Run, bool Succeeded)> RunAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset started = timeProvider.GetUtcNow();
        int processed = 0;
        bool finished = true;
        bool succeeded = true;
        string? last = (await checkpoints.GetAsync(LastRow, cancellationToken))?.Value;
        int first = Rebuilds.ToList().FindIndex(r => r.Job == last) + 1;
        foreach (Rebuild rebuild in Rebuilds.Skip(first).Concat(Rebuilds.Take(first)))
        {
            // Out of time: the next run starts with this one.
            if (timeProvider.GetUtcNow() - started >= Budget)
            {
                finished = false;
                break;
            }

            try
            {
                // Noted before anything is done for it, so that whatever is slow or fails, and a run the platform stops,
                // counts as its turn. Losing the write to another run is fine.
                await checkpoints.SaveAsync(LastRow, rebuild.Job, (await checkpoints.GetAsync(LastRow, cancellationToken))?.Version, cancellationToken);
                (int items, bool done, bool failed) = await RunAsync(rebuild, started, cancellationToken);
                processed += items;
                finished &= done;
                succeeded &= !failed;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                LogFailed(logger, rebuild.Job, exception);
                finished = succeeded = false;
            }
        }

        return (new JobRun(processed, finished), succeeded);
    }

    private async Task<(int Processed, bool Finished, bool Failed)> RunAsync(Rebuild rebuild, DateTimeOffset started, CancellationToken cancellationToken)
    {
        Versioned<string?>? saved = await checkpoints.GetAsync(StateRow(rebuild.Job), cancellationToken);
        State? state = State.Parse(saved?.Value);
        if (state is null || state.Revision < rebuild.Revision)
        {
            LogUnconfirmed(logger, rebuild.Job, rebuild.Revision);
            return (0, false, false);
        }

        if (state.Revision > rebuild.Revision || state.Phase == Phase.Done)
        {
            return (0, true, false);
        }

        VersionToken? version = saved!.Version;
        Phase phase = state.Phase;
        if (phase != Phase.Second && started - state.Since >= Settling)
        {
            phase = Phase.Second;
        }
        else if (phase == Phase.Confirmed)
        {
            phase = Phase.First;
        }
        else if (phase == Phase.Waiting)
        {
            return (0, false, false);
        }

        if (phase != state.Phase)
        {
            // Forget the position first, then note the pass: a run that stops in between forgets again. It is written also
            // when there is none, so that a step already under way, which read it before, can no longer save its own and
            // have this pass skip what it went by. A write that is lost to another run leaves the pass to the next run.
            VersionToken? position = (await checkpoints.GetAsync(rebuild.PositionRow, cancellationToken))?.Version;
            if ((await checkpoints.SaveAsync(rebuild.PositionRow, null, position, cancellationToken)).Status != ConditionalWriteStatus.Updated
                || (version = await SaveAsync(rebuild, phase, state.Since, version, cancellationToken)) is null)
            {
                return (0, false, false);
            }
        }

        int processed = 0;
        while (timeProvider.GetUtcNow() - started < Budget)
        {
            // Each step in a scope of its own, as when its job is started: nothing it read is kept for the next.
            QxResult<JobRun> step = await dispatcher.SendAsync(WorkerJobs.Parse(rebuild.Job, [], out _)!, cancellationToken);
            if (!step.IsSuccess)
            {
                LogRefused(logger, rebuild.Job, step.Error!.Code);
                return (processed, false, true);
            }

            processed += step.Value.Processed;
            if (step.Value.Finished)
            {
                bool done = phase == Phase.Second;
                if (await SaveAsync(rebuild, done ? Phase.Done : Phase.Waiting, state.Since, version, cancellationToken) is null)
                {
                    return (processed, false, false);
                }

                if (done)
                {
                    LogDone(logger, rebuild.Job, rebuild.Revision, processed);
                }

                return (processed, done, false);
            }
        }

        return (processed, false, false);
    }

    // The new version, or null when another run changed the row since it was read.
    private async Task<VersionToken?> SaveAsync(Rebuild rebuild, Phase phase, DateTimeOffset confirmed, VersionToken? expected, CancellationToken cancellationToken)
    {
        ConditionalWriteResult result = await checkpoints.SaveAsync(StateRow(rebuild.Job), new State(rebuild.Revision, phase, confirmed).ToString(), expected, cancellationToken);
        return result.Status == ConditionalWriteStatus.Updated ? result.Version : null;
    }

    /// <summary>One rebuild.</summary>
    /// <param name="Job">The job that runs it (<see cref="WorkerJobs"/>).</param>
    /// <param name="PositionRow">The row its handler keeps its position in.</param>
    /// <param name="Revision">Raised when everything has to be gone through again.</param>
    public sealed record Rebuild(string Job, string PositionRow, int Revision);

    private enum Phase
    {
        /// <summary>The rollout is confirmed; no pass has started.</summary>
        Confirmed,

        /// <summary>The first pass is under way.</summary>
        First,

        /// <summary>The first pass is finished; the second waits for its time.</summary>
        Waiting,

        /// <summary>The second pass is under way.</summary>
        Second,
        Done,
    }

    // Since: when the rollout was confirmed.
    private sealed record State(int Revision, Phase Phase, DateTimeOffset Since)
    {
        // One that does not read counts as none, so the next deployment has the rebuild run again, which is always safe.
        public static State? Parse(string? text) =>
            text?.Split(' ') is [var revision, var phase, var since]
            && int.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            && Enum.TryParse(phase, out Phase parsed) && Enum.IsDefined(parsed)
            && DateTimeOffset.TryParseExact(since, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset at)
                ? new State(number, parsed, at)
                : null;

        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Revision} {Phase} {Since:O}");
    }

    [LoggerMessage(EventId = 4024, Level = LogLevel.Information, Message = "Catch-up: {Job} (revision {Revision}) is finished; the last run processed {Processed}.")]
    private static partial void LogDone(ILogger logger, string job, int revision, int processed);

    [LoggerMessage(EventId = 4025, Level = LogLevel.Error, Message = "Catch-up: {Job} failed; the next run goes on with it.")]
    private static partial void LogFailed(ILogger logger, string job, Exception exception);

    [LoggerMessage(EventId = 4026, Level = LogLevel.Error, Message = "Catch-up: {Job} was refused with {Code}; the next run tries again.")]
    private static partial void LogRefused(ILogger logger, string job, string code);

    [LoggerMessage(EventId = 4031, Level = LogLevel.Warning, Message = "Catch-up: {Job} (revision {Revision}) waits for a deployment to confirm its rollout.")]
    private static partial void LogUnconfirmed(ILogger logger, string job, int revision);
}
