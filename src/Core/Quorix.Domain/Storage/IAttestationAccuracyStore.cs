// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Domain.Storage;

/// <summary>
/// Each agent's attestation accuracy: one contribution per agent and claim with a total, changed in one transaction, so
/// scoring a claim again changes nothing. An aggregate, cleared and rebuilt with the others.
/// </summary>
public interface IAttestationAccuracyStore
{
    /// <summary>Scores the agent's report on the claim, replacing an earlier score of it.</summary>
    Task<AggregateWrite> ApplyAsync(QxId agentId, QxId claimId, bool right, CancellationToken cancellationToken);

    /// <summary>The agent's totals; one point read.</summary>
    Task<AttestationAccuracy> GetAsync(QxId agentId, CancellationToken cancellationToken);
}
