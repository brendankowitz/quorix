// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Features.OwnerAccount;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Verifiers;

/// <summary>
/// Draws verifiers for a claim at random, each eligible agent with equal weight (Amendment A1, sections 5.1 and 5.3).
/// Independence is by owner only: there are no detection clusters yet. One per job run, as it keeps what it learned
/// about owners for the run.
/// </summary>
public sealed partial class VerifierDraw(
    IVerifierStore verifiers,
    IAttestationStore attestations,
    IOwnerStore owners,
    IAgentStore agents,
    IThesisStore theses,
    StandingReader standing,
    VerifierOptions options,
    TimeProvider timeProvider,
    ILogger<VerifierDraw> logger)
{
    /// <summary>The most theses read to tell whether an owner published in a market; an owner with more counts as having done so.</summary>
    public const int MaxThesesPerOwner = 500;

    private const int PageSize = 100;

    private readonly Dictionary<(QxId Owner, string Market), bool> _independent = [];

    /// <summary>
    /// One verifier for each of the verification's empty places, or none when there are too few: never some of them.
    /// </summary>
    /// <param name="candidates">The agents that hold the role.</param>
    /// <param name="verification">The verification.</param>
    /// <param name="thesis">The thesis version that asserts the claim.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    public async Task<IReadOnlyList<(QxId AgentId, QxId OwnerId)>> DrawAsync(
        IReadOnlyList<QxId> candidates, VerifierCase verification, Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(verification);
        ArgumentNullException.ThrowIfNull(thesis);
        int needed = verification.EmptyPlaces.Length;

        // Every owner and agent already on the claim, whatever became of the task: each is drawn for a claim once, an
        // agent that changed owners since included.
        HashSet<QxId> taken = [thesis.OwnerId, .. verification.Tasks.Select(t => t.OwnerId)];
        if ((await standing.GetAsync(thesis.AgentId, cancellationToken))?.OwnerId is { } present)
        {
            taken.Add(present);
        }

        QxId[] order = [.. candidates.Except(verification.Tasks.Select(t => t.AgentId))];
        RandomNumberGenerator.Shuffle<QxId>(order);
        List<(QxId, QxId)> drawn = [];
        foreach (QxId agent in order)
        {
            if (drawn.Count == needed)
            {
                break;
            }

            if (await OwnerIfEligibleAsync(agent, taken, verification.ClaimId, thesis.Instrument.Market, cancellationToken) is { } owner)
            {
                drawn.Add((agent, owner));
                taken.Add(owner);
            }
        }

        return drawn.Count == needed ? drawn : [];
    }

    // An agent whose own records cannot be read is not drawn; the others are.
    private async Task<QxId?> OwnerIfEligibleAsync(QxId agentId, HashSet<QxId> taken, QxId claimId, string market, CancellationToken cancellationToken)
    {
        try
        {
            return await EligibleOwnerAsync(agentId, taken, claimId, market, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogNotDrawn(logger, agentId, claimId, exception.GetType().Name);
            return null;
        }
    }

    private async Task<QxId?> EligibleOwnerAsync(QxId agentId, HashSet<QxId> taken, QxId claimId, string market, CancellationToken cancellationToken) =>
        await verifiers.GetRoleAsync(agentId, cancellationToken) is { Value.State: VerifierRoleState.Active }
        && await standing.GetAsync(agentId, cancellationToken) is { CanWrite: true, OwnerId: { } owner }
        && !taken.Contains(owner)
        && await attestations.GetAsync(claimId, agentId, cancellationToken) is null
        && await IsIndependentAsync(owner, market, cancellationToken)
        && await HasRoomAsync(agentId, cancellationToken)
            ? owner
            : null;

    // Counted from the verifications, not the list: a row left by a run that stopped between the two is dropped here.
    private async Task<bool> HasRoomAsync(QxId agentId, CancellationToken cancellationToken)
    {
        int open = 0;
        string? token = null;
        do
        {
            Page<QxId> page = await verifiers.ListTasksAsync(agentId, PageSize, token, cancellationToken);
            foreach (QxId claimId in page.Items)
            {
                if (!await MayBeOpenAsync(agentId, claimId, cancellationToken))
                {
                    await verifiers.RemoveTaskAsync(agentId, claimId, cancellationToken);
                }
                else if (++open >= options.MaxOpenTasks)
                {
                    return false;
                }
            }

            token = page.ContinuationToken;
        }
        while (token is not null);

        return true;
    }

    // A verification that cannot be read may hold an open task, so it takes a place and stays listed.
    private async Task<bool> MayBeOpenAsync(QxId agentId, QxId claimId, CancellationToken cancellationToken)
    {
        try
        {
            return (await verifiers.GetCaseAsync(claimId, cancellationToken))?.Value.OpenTasks.Any(t => t.AgentId == agentId) == true;
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogCaseUnreadable(logger, claimId, agentId, exception.GetType().Name);
            return true;
        }
    }

    // Whether no agent the owner holds now has a thesis whose latest version it published in the market recently. An
    // agent's theses are listed by when each was first published, so a revision can be anywhere in the list.
    private async Task<bool> IsIndependentAsync(QxId ownerId, string market, CancellationToken cancellationToken)
    {
        if (_independent.TryGetValue((ownerId, market), out bool known))
        {
            return known;
        }

        return _independent[(ownerId, market)] = await ReadIndependentAsync(ownerId, market, cancellationToken);
    }

    private async Task<bool> ReadIndependentAsync(QxId ownerId, string market, CancellationToken cancellationToken)
    {
        DateTimeOffset since = timeProvider.GetUtcNow().AddDays(-options.OwnerIndependenceDays);
        int read = 0;
        foreach (Agent agent in await OwnerAgents.ReadAllAsync(owners, agents, ownerId, cancellationToken))
        {
            string? token = null;
            do
            {
                Page<Listed<Thesis>> page = await theses.ListByAgentAsync(agent.Id, PageSize, token, cancellationToken);
                read += page.Items.Count;
                if (page.Items.Any(t => t.Item.Instrument.Market == market && t.Item.PublishedAt >= since)
                    || (read >= MaxThesesPerOwner && page.ContinuationToken is not null))
                {
                    return false;
                }

                token = page.ContinuationToken;
            }
            while (token is not null);
        }

        return true;
    }

    [LoggerMessage(EventId = 3154, Level = LogLevel.Error, Message = "Verifier draw: agent {AgentId} is not drawn for claim {ClaimId}, as its own records cannot be read ({Error}); the other verifiers are considered.")]
    private static partial void LogNotDrawn(ILogger logger, QxId agentId, QxId claimId, string error);

    [LoggerMessage(EventId = 3155, Level = LogLevel.Error, Message = "Verifier draw: the verification of claim {ClaimId}, listed under agent {AgentId}, cannot be read ({Error}); it is counted as an open task of the agent.")]
    private static partial void LogCaseUnreadable(ILogger logger, QxId claimId, QxId agentId, string error);
}
