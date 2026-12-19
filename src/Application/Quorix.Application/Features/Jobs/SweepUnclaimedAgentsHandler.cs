// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Quorix.Application.Results;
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
/// releases each slot. A claim that confirms the handle first changes the row and the release fails; a claim
/// that reserves its slot first then fails to confirm the released handle and gives the slot back itself.
/// The position is saved under the token read, so of two overlapping runs the second does not move it back.
/// </remarks>
public sealed class SweepUnclaimedAgentsHandler(
    IAgentStore agents,
    IAgentClaimStore claims,
    IOwnerStore owners,
    IJobCheckpointStore checkpoints,
    TimeProvider timeProvider) : IRequestHandler<SweepUnclaimedAgents, QxResult<JobRun>>
{
    /// <summary>The checkpoint's job name.</summary>
    public const string Job = "unclaimed-agents";

    /// <summary>The most reservations one run looks at.</summary>
    public const int MaxPerRun = 500;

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
        int processed = 0;
        int pages = 0;
        do
        {
            pages++;
            Page<ProvisionalHandle> page = await agents.ListProvisionalHandlesAsync(cutoff, PageSize, token, cancellationToken);
            foreach (ProvisionalHandle reservation in page.Items)
            {
                await SweepAsync(reservation, now, cancellationToken);
                processed++;
            }

            token = page.ContinuationToken;
        }
        while (token is not null && processed < MaxPerRun && pages < MaxPagesPerRun);

        string? next = token is null ? null : cutoff.UtcTicks.ToString(CultureInfo.InvariantCulture) + ":" + token;
        ConditionalWriteResult result = await checkpoints.SaveAsync(Job, next, saved?.Version, cancellationToken);
        return QxResult.Success(new JobRun(processed, token is null && result.Status == ConditionalWriteStatus.Updated));
    }

    private async Task SweepAsync(ProvisionalHandle reservation, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await claims.GetRedeemerAsync(reservation.AgentId, cancellationToken) is not { } redeemer)
        {
            await agents.ReleaseHandleAsync(reservation, cancellationToken);
            return;
        }

        if (reservation.UnclaimedUntil + RedeemedHold >= now
            || (await agents.GetAsync(reservation.AgentId, cancellationToken))?.Value.OwnerId is not null)
        {
            return;
        }

        if (await agents.ReleaseHandleAsync(reservation, cancellationToken))
        {
            await owners.ReleaseAgentSlotAsync(redeemer, reservation.AgentId, cancellationToken);
        }
    }

    private static (DateTimeOffset Cutoff, string Token) Parse(string position)
    {
        int colon = position.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && long.TryParse(position.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
            && ticks <= DateTimeOffset.MaxValue.UtcTicks && colon + 1 < position.Length
                ? (new DateTimeOffset(ticks, TimeSpan.Zero), position[(colon + 1)..])
                : throw new InvalidOperationException($"The saved position of job {Job} is malformed; delete its checkpoint row to start again.");
    }
}
