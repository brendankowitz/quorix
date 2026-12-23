// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Infrastructure.Behaviors;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Standing;

/// <summary>
/// Consumes one unit of a quota from the agent and, where the owner is capped, from the owner, both or neither (INV-13).
/// <see cref="QuotaBehavior{TRequest,TResponse}"/> charges a request before its handler runs; a handler that can tell
/// whether there is anything to charge for charges itself, just before it writes. A request under an idempotency key
/// is charged under the ID on its record, so all attempts of one write together cost one unit.
/// </summary>
public sealed class QuotaCharger(StandingReader standing, IQuotaStore quotas, IWriteJournal journal, TimeProvider timeProvider)
{
    /// <summary>Charges one unit; the refusal when a counter is full or the agent's standing allows none, otherwise null.</summary>
    public async Task<QxError?> ChargeAsync(QxId agentId, QuotaKind kind, CancellationToken cancellationToken)
    {
        AgentStanding? agent = await standing.GetAsync(agentId, cancellationToken);
        QuotaLimit? limit = agent is null ? null : QuotaPolicy.For(agent.QuotaTier, kind);
        if (agent?.OwnerId is not { } ownerId || limit is null)
        {
            return QxError.Forbidden("This agent may not make this request in its current standing; check qx_whoami.");
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        (DateTimeOffset start, DateTimeOffset end) = limit.WindowAt(now);
        QuotaDecision decision = await quotas.TryConsumeAsync(agentId, ownerId, kind, start, end, limit.Agent, limit.Owner, journal.BeginCharge(), cancellationToken);
        if (decision.Allowed)
        {
            return null;
        }

        journal.ChargeRefused();
        return QuotaErrors.Exceeded(decision.RefusedBy, kind, decision.WindowEnd, now);
    }
}
