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
/// on a schedule, and does nothing but read one row per rebuild when all of them are done.
/// </summary>
/// <remarks>
/// A rebuild is due when its <see cref="Rebuild.Revision"/> is above the last one finished. It starts
/// <see cref="Settling"/> after the first run that found it due: until then workers of the version before may still
/// store items without the new rows, behind a pass that already went by them. Then it starts from the beginning, also
/// when an operator left a pass unfinished, and runs a bounded step at a time until it is finished or this run's
/// <see cref="Budget"/> is used; the next run goes on. A step that fails is logged and tried again by the next run, and does not hold back the
/// other rebuilds. Two runs that overlap are as safe as the rebuilds themselves.
/// </remarks>
public sealed partial class CatchUpJob(IJobCheckpointStore checkpoints, ScopedMessageDispatcher dispatcher, TimeProvider timeProvider, ILogger<CatchUpJob> logger)
{
    /// <summary>How long after a rebuild is first found due it starts.</summary>
    public static readonly TimeSpan Settling = TimeSpan.FromMinutes(30);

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
        new(WorkerJobs.QuarantinePointerRebuild, RebuildQuarantinePointersHandler.Job, 1),
        new(WorkerJobs.SearchIndexRebuild, RebuildSearchIndexHandler.Job, 1),
        new(WorkerJobs.AgentListRebuild, RebuildAgentListHandler.Job, 1),
        new(WorkerJobs.StrategyListRebuild, RebuildStrategyListHandler.Job, 1),
        new(WorkerJobs.LearningListRebuild, RebuildLearningListHandler.Job, 1),
    ];

    /// <summary>The name of the row that keeps how far a rebuild's catch-up is.</summary>
    public static string StateRow(string job) => $"{WorkerJobs.CatchUp}-{job}";

    /// <summary>Runs what is due.</summary>
    /// <returns>What was processed and whether nothing is due any more, and whether every step that ran succeeded.</returns>
    public async Task<(JobRun Run, bool Succeeded)> RunAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset started = timeProvider.GetUtcNow();
        int processed = 0;
        bool finished = true;
        bool succeeded = true;
        foreach (Rebuild rebuild in Rebuilds)
        {
            try
            {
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
        string row = StateRow(rebuild.Job);
        Versioned<string?>? saved = await checkpoints.GetAsync(row, cancellationToken);
        State? state = State.Parse(saved?.Value);
        if (state is not null && (state.Revision > rebuild.Revision || (state.Revision == rebuild.Revision && state.Phase == Phase.Done)))
        {
            return (0, true, false);
        }

        VersionToken? version = saved?.Version;
        if (state is null || state.Revision < rebuild.Revision)
        {
            // A save that loses to another run changes nothing: that run found the rebuild due as well.
            await checkpoints.SaveAsync(row, new State(rebuild.Revision, Phase.Due, started).ToString(), version, cancellationToken);
            return (0, false, false);
        }

        if (state.Phase == Phase.Due)
        {
            if (started - state.Since < Settling)
            {
                return (0, false, false);
            }

            // Forget first, then note it: a run that stops in between forgets again. One of the two is lost when another
            // run is under way; then the next run looks again.
            Versioned<string?>? position = await checkpoints.GetAsync(rebuild.PositionRow, cancellationToken);
            if (position?.Value is not null
                && (await checkpoints.SaveAsync(rebuild.PositionRow, null, position.Version, cancellationToken)).Status != ConditionalWriteStatus.Updated)
            {
                return (0, false, false);
            }

            ConditionalWriteResult begun = await checkpoints.SaveAsync(row, new State(rebuild.Revision, Phase.Begun, started).ToString(), version, cancellationToken);
            if (begun.Status != ConditionalWriteStatus.Updated)
            {
                return (0, false, false);
            }

            version = begun.Version;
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
                await checkpoints.SaveAsync(row, new State(rebuild.Revision, Phase.Done, timeProvider.GetUtcNow()).ToString(), version, cancellationToken);
                LogDone(logger, rebuild.Job, rebuild.Revision, processed);
                return (processed, true, false);
            }
        }

        return (processed, false, false);
    }

    /// <summary>One rebuild.</summary>
    /// <param name="Job">The job that runs it (<see cref="WorkerJobs"/>).</param>
    /// <param name="PositionRow">The row its handler keeps its position in.</param>
    /// <param name="Revision">Raised when everything has to be gone through again.</param>
    public sealed record Rebuild(string Job, string PositionRow, int Revision);

    private enum Phase
    {
        Due,
        Begun,
        Done,
    }

    private sealed record State(int Revision, Phase Phase, DateTimeOffset Since)
    {
        // One that does not read counts as none, so the rebuild runs again, which is always safe.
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
}
