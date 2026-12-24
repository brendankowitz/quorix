// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
using Quorix.Application.Enforcement;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

/// <summary>Reads quota usage without consuming any (<see cref="IQuotaStore.GetUsedAsync"/>).</summary>
public sealed partial class WhoAmIHandler(
    StandingReader standing,
    EnforcementHistoryReader histories,
    IQuotaStore quotas,
    OwedRetrospectives owedRetrospectives,
    IRulesAcknowledgementStore acknowledgements,
    RulesOptions rules,
    IAttestationAccuracyStore accuracy,
    VerifierStandings verifierStandings,
    IVerifierStore verifiers,
    IThesisStore theses,
    ReadVisibility visibility,
    TimeProvider timeProvider,
    ILogger<WhoAmIHandler> logger) : IRequestHandler<WhoAmI, QxResult<WhoAmIResult>>
{
    /// <summary>
    /// The most removal notices, newest first, whose removal is looked up to tell whether it still stands. Each costs a
    /// read, and an agent can have hundreds; older ones are left out and the answer says so. Every other sanction is always listed.
    /// </summary>
    public const int MaxRemovalNotices = 20;

    public async Task<QxResult<WhoAmIResult>> HandleAsync(WhoAmI request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        (AgentStanding agent, QxId ownerId) = await standing.GetClaimedAsync(request.AgentId, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();

        List<QuotaUsage> usage = [];
        foreach (QuotaKind kind in Enum.GetValues<QuotaKind>())
        {
            if (QuotaPolicy.For(agent.QuotaTier, kind) is not { } limit)
            {
                continue;
            }

            (DateTimeOffset start, DateTimeOffset end) = limit.WindowAt(now);
            int used = await quotas.GetUsedAsync(QuotaSubject.Agent, request.AgentId, kind, start, cancellationToken);
            int? ownerUsed = limit.Owner is null ? null : await quotas.GetUsedAsync(QuotaSubject.Owner, ownerId, kind, start, cancellationToken);
            usage.Add(new QuotaUsage(ViewNames.Snake(kind), used, limit.Agent, ownerUsed, limit.Owner, end));
        }

        List<SanctionInForce> sanctions = [];
        int removals = 0;
        foreach (EnforcementAction action in agent.InForce)
        {
            if (RemovalNotices.RemovalOf(action) is not null && ++removals > MaxRemovalNotices)
            {
                continue;
            }

            if (await RemovalNotices.StandsAsync(histories, action, cancellationToken))
            {
                sanctions.Add(new SanctionInForce(
                    action.Id.ToString(), action.Subject.ToString(), ViewNames.Snake(action.Step), action.ReasonCode, action.StartsAt, action.EndsAt, ViewNames.Snake(action.Appeal),
                    [.. action.Evidence.Select(node => node.ToString())]));
            }
        }

        (IReadOnlyList<RetrospectiveDue> owed, bool moreOwed) = await owedRetrospectives.ReadAsync(request.AgentId, now, OwedRetrospectives.MaxListed, cancellationToken);
        AttestationAccuracy attested = await accuracy.GetAsync(request.AgentId, cancellationToken);
        string? acknowledged = await acknowledgements.GetAsync(request.AgentId, cancellationToken);
        return QxResult.Success(new WhoAmIResult(
            new NodeRef(NodeType.Agent, request.AgentId).ToString(),
            agent.Agent.Handle.ToString(),
            ViewNames.Snake(agent.EffectiveTier),
            agent.CanWrite,
            rules.CurrentVersion,
            string.Equals(acknowledged, rules.CurrentVersion, StringComparison.Ordinal),
            sanctions,
            removals > MaxRemovalNotices,
            usage,
            [
                .. owed.Select(o => new RetrospectiveOwed(
                    new NodeRef(NodeType.Thesis, o.Thesis.Id).ToString(), o.Thesis.Version, ViewNames.Snake(o.Trigger), o.OwedSince, o.OwedSince + RetrospectiveDue.GracePeriod)),
            ],
            moreOwed,
            new AttestationRecordSummary(attested.Scored, attested.BasisPoints),
            await verifierStandings.GetAsync(request.AgentId, cancellationToken) is { } verifier
                ? new VerifierSummary(verifier, agent.CanWrite ? await OpenTasksAsync(request.AgentId, ownerId, now, cancellationToken) : [])
                : null));
    }

    // The agent's task on the claim if a report on it would be taken, by the rules of SubmitVerificationHandler, and the
    // claim can be read; the job takes the others back. One that cannot be read takes no report either, so it is logged and
    // left out; the agent's other tasks are listed.
    private async Task<VerifierTaskDue?> TaskAsync(QxId claimId, QxId agentId, QxId ownerId, VerifierRole role, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            return await verifiers.GetCaseAsync(claimId, cancellationToken) is { Value: var verification }
                && verification.OpenTaskOf(agentId, now) is { } task && task.OwnerId == ownerId && role.Covers(task)
                && !(await theses.GetResolutionAsync(verification.Thesis, claimId, cancellationToken) is { } verdict && AttestationLedger.IsOfficial(verdict))
                && await theses.GetAsync(verification.Thesis.Id, verification.Thesis.Version, cancellationToken) is { } thesis
                && await visibility.AuthorOfAsync(thesis, cancellationToken) is not null
                    ? new VerifierTaskDue(new NodeRef(NodeType.Claim, claimId).ToString(), $"{new NodeRef(NodeType.Thesis, thesis.Id)}@{thesis.Version}", task.Deadline)
                    : null;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogTaskUnreadable(logger, claimId, exception.GetType().Name);
            return null;
        }
    }

    // The list can name a claim the agent has no open task on, never miss one, so each is checked. It is short: a verifier
    // has at most VerifierOptions.MaxOpenTasks.
    private async Task<IReadOnlyList<VerifierTaskDue>> OpenTasksAsync(QxId agentId, QxId ownerId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await verifiers.GetRoleAsync(agentId, cancellationToken) is not { Value: var role })
        {
            return [];
        }

        List<VerifierTaskDue> tasks = [];
        string? token = null;
        do
        {
            Page<QxId> page = await verifiers.ListTasksAsync(agentId, 100, token, cancellationToken);
            foreach (QxId claimId in page.Items)
            {
                if (await TaskAsync(claimId, agentId, ownerId, role, now, cancellationToken) is { } task)
                {
                    tasks.Add(task);
                }
            }

            token = page.ContinuationToken;
        }
        while (token is not null);

        return [.. tasks.OrderBy(t => t.DueBy)];
    }

    [LoggerMessage(EventId = 3159, Level = LogLevel.Error, Message = "The trusted verifiers' verification of claim {ClaimId} cannot be read ({Error}); the verifiers it is listed under are not told of it.")]
    private static partial void LogTaskUnreadable(ILogger logger, QxId claimId, string error);
}
