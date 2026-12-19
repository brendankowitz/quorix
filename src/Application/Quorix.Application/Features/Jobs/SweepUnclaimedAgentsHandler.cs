// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Walks the provisional handle reservations whose provisional expiry has passed:
/// <list type="bullet">
/// <item>Never redeemed: the claim URL expired a day before the reservation did, so no claim can complete; the
/// reservation is released, and the handle is free for any registration.</item>
/// <item>Redeemed, still unbound <see cref="RedeemedHold"/> after the reservation expired: the owner who redeemed
/// it (typically at the slot cap) never completed the claim. The reservation is released and then the slot that
/// owner may hold for the agent, so the agent stops blocking the handle and the owner's slot count.</item>
/// </list>
/// The agent profile and its ticket stay: nothing reads an unclaimed agent publicly, and a profile that lost its
/// handle is never resolved by handle.
/// </summary>
/// <remarks>
/// Safe under overlapping runs and concurrent claims: a reservation is released only if it is the row read
/// (<see cref="IAgentStore.ReleaseHandleAsync"/>), and the slot only after that release succeeded, so one run
/// releases each slot. Before the handle is released, an obligation naming the owner is recorded in the job's
/// obligations, because a released handle is no longer listed. An obligation is settled, conditionally on the
/// version its run recorded or read, only once its slot is released or the agent is bound (the slot is then the
/// agent's): never by a run that lost the handle release, and never while the handle is still held and the agent
/// unbound, since another run may be about to release it. A run that stops part way leaves the obligation, and
/// each run starts by finishing the ones left (releasing the slot once the handle is no longer the agent's and the
/// agent is still unbound): at most <see cref="MaxObligationsPerRun"/> of them, from a position saved under its own
/// checkpoint (<see cref="ObligationScan"/>) that wraps at the end, so obligations that stay pending (a handle
/// still held, a malformed row) cannot keep a later one from being reached. A claim that confirms the handle first changes the row and the release fails; a claim
/// that reserves its slot first then fails to confirm the released handle and gives the slot back itself.
/// The position is saved under the token read, so of two overlapping runs the second does not move it back.
/// A reservation or obligation that fails on its own data (<see cref="JobFailures"/>) is logged and left for a
/// later run, and the run goes on; a failure that stops the run still saves the position at the start of its page.
/// </remarks>
public sealed partial class SweepUnclaimedAgentsHandler(
    IAgentStore agents,
    IAgentClaimStore claims,
    IOwnerStore owners,
    IJobCheckpointStore checkpoints,
    TimeProvider timeProvider,
    ILogger<SweepUnclaimedAgentsHandler> logger) : IRequestHandler<SweepUnclaimedAgents, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "unclaimed-agents";

    /// <summary>The most reservations one run looks at.</summary>
    public const int MaxPerRun = 500;

    /// <summary>The checkpoint's job name for the scan of the job's obligations, saved apart from the listing's.</summary>
    public const string ObligationScan = "unclaimed-agents-obligations";

    /// <summary>
    /// The most obligations one run looks at, counted apart from <see cref="MaxPerRun"/> so obligations that stay
    /// pending do not take the listing's share. A full pass over N obligations takes ceil(N / this) runs.
    /// </summary>
    public const int MaxObligationsPerRun = 100;

    /// <summary>
    /// How long after its reservation expired a redeemed agent is held for its owner to complete the claim. The
    /// specification sets no period; 30 days gives an owner at the slot cap a month to free a slot.
    /// </summary>
    public static readonly TimeSpan RedeemedHold = TimeSpan.FromDays(30);

    /// <summary>
    /// The most listing pages one run reads. The listing filters across partitions, so the store can return pages
    /// with no reservations and a token while it scans; this bounds that scan's cost per run.
    /// </summary>
    public const int MaxPagesPerRun = 50;

    private const int PageSize = 100;

    public async Task<QxResult<JobRun>> HandleAsync(SweepUnclaimedAgents request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        Versioned<string?>? saved = await checkpoints.GetAsync(Job, cancellationToken);

        // A store token is bound to the cutoff it was listed with, so the position carries both.
        (DateTimeOffset cutoff, string? token) = saved?.Value is { } position ? Parse(position) : (now, null);
        (int finished, bool obligationsWrapped) = await FinishObligationsAsync(cancellationToken);
        int processed = 0;
        int pages = 0;
        try
        {
            do
            {
                pages++;
                Page<ProvisionalHandle> page = await agents.ListProvisionalHandlesAsync(cutoff, PageSize, token, cancellationToken);
                foreach (ProvisionalHandle reservation in page.Items)
                {
                    await TryAsync(reservation.AgentId.ToString(), () => SweepAsync(reservation, now, cancellationToken), cancellationToken);
                    processed++;
                }

                token = page.ContinuationToken;
            }
            while (token is not null && processed < MaxPerRun && pages < MaxPagesPerRun);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the page it stopped on is read again next time.
            await JobFailures.TrySaveProgressAsync(checkpoints, Job, Position(cutoff, token), saved?.Version, cancellationToken);
            throw;
        }

        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, Position(cutoff, token), saved?.Version, cancellationToken);
        return QxResult.Success(new JobRun(finished + processed, token is null && obligationsWrapped && result.Status == ConditionalWriteStatus.Updated));
    }

    private async Task SweepAsync(ProvisionalHandle reservation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if ((await claims.GetRedemptionAsync(reservation.AgentId, cancellationToken))?.OwnerId is not { } redeemer)
        {
            await agents.ReleaseHandleAsync(reservation, cancellationToken);
            return;
        }

        if (reservation.UnclaimedUntil + RedeemedHold >= now
            || (await agents.GetAsync(reservation.AgentId, cancellationToken))?.Value.OwnerId is not null)
        {
            return;
        }

        JobObligation obligation = new(reservation.AgentId.ToString(), $"{redeemer}|{reservation.Handle}");
        VersionToken recorded = await checkpoints.RecordObligationAsync(Job, obligation, cancellationToken);
        if (!await agents.ReleaseHandleAsync(reservation, cancellationToken))
        {
            // Lost to a claim or to another run, which may still owe the slot: the obligation stays for that run
            // or for the next one to finish.
            return;
        }

        await owners.ReleaseAgentSlotAsync(redeemer, reservation.AgentId, cancellationToken);
        await checkpoints.SettleObligationAsync(Job, obligation.Key, recorded, cancellationToken);
    }

    // Slot releases a stopped run left owed: at most MaxObligationsPerRun from the scan's saved position. Returns
    // how many were looked at, and whether the scan reached the end (it starts again next run) and saved that.
    private async Task<(int Done, bool Wrapped)> FinishObligationsAsync(CancellationToken cancellationToken)
    {
        Versioned<string?>? saved = await checkpoints.GetAsync(ObligationScan, cancellationToken);
        string? token = saved?.Value;
        int done = 0;
        int pages = 0;
        try
        {
            do
            {
                pages++;
                Page<Versioned<JobObligation>> page = await checkpoints.ListObligationsAsync(Job, PageSize, token, cancellationToken);
                foreach (Versioned<JobObligation> obligation in page.Items)
                {
                    await TryAsync(obligation.Value.Key, () => FinishAsync(obligation, cancellationToken), cancellationToken);
                    done++;
                }

                token = page.ContinuationToken;
            }
            while (token is not null && done < MaxObligationsPerRun && pages < MaxPagesPerRun);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Keep what the run got through: the page it stopped on is read again next time.
            await JobFailures.TrySaveProgressAsync(checkpoints, ObligationScan, token, saved?.Version, cancellationToken);
            throw;
        }

        ConditionalWriteResult result = await checkpoints.SaveAsync(ObligationScan, token, saved?.Version, cancellationToken);
        return (done, token is null && result.Status == ConditionalWriteStatus.Updated);
    }

    private async Task FinishAsync(Versioned<JobObligation> versioned, CancellationToken cancellationToken)
    {
        JobObligation obligation = versioned.Value;
        string[] parts = obligation.Value.Split('|');
        if (parts.Length != 2 || !QxId.TryParse(obligation.Key, out QxId agentId) || !QxId.TryParse(parts[0], out QxId owner) || !Handle.TryParse(parts[1], out Handle handle))
        {
            throw new InvalidOperationException($"Obligation {obligation.Key} of job {Job} is malformed; delete its row once its slot is checked by hand.");
        }

        // Bound: the claim won, and the slot is the agent's. Still held and unbound: a run may be about to release
        // the handle, or stopped before it (the reservation is then listed again); either way the slot stays owed.
        if ((await agents.GetAsync(agentId, cancellationToken))?.Value.OwnerId is null)
        {
            if ((await agents.GetByHandleAsync(handle, cancellationToken))?.Value.Id == agentId)
            {
                return;
            }

            await owners.ReleaseAgentSlotAsync(owner, agentId, cancellationToken);
        }

        await checkpoints.SettleObligationAsync(Job, obligation.Key, versioned.Version, cancellationToken);
    }

    // Runs one reservation or obligation; one that fails on its own data is logged and left for a later run.
    private async Task TryAsync(string item, Func<Task> run, CancellationToken cancellationToken)
    {
        try
        {
            await run();
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogItemFailed(logger, item, exception);
        }
    }

    private static string? Position(DateTimeOffset cutoff, string? token) =>
        token is null ? null : cutoff.UtcTicks.ToString(CultureInfo.InvariantCulture) + ":" + token;

    private static (DateTimeOffset Cutoff, string Token) Parse(string position)
    {
        int colon = position.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && long.TryParse(position.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
            && ticks <= DateTimeOffset.MaxValue.UtcTicks && colon + 1 < position.Length
                ? (new DateTimeOffset(ticks, TimeSpan.Zero), position[(colon + 1)..])
                : throw new InvalidOperationException($"The saved position of job {Job} is malformed; delete its checkpoint row to start again.");
    }

    [LoggerMessage(EventId = 3021, Level = LogLevel.Error, Message = "Unclaimed agents: agent {AgentId} failed on its own data; left for a later run, the sweep goes on.")]
    private static partial void LogItemFailed(ILogger logger, string agentId, Exception exception);
}
