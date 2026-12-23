// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>A track record store in which the verdict on one claim cannot be counted, as when the stored tallies are damaged.</summary>
internal sealed class FailingTrackRecordStore(ITrackRecordStore inner) : ITrackRecordStore
{
    /// <summary>The claim whose verdict cannot be counted.</summary>
    public QxId? Claim { get; set; }

    public Task<bool> ApplyToAgentAsync(QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, CancellationToken cancellationToken) =>
        claimId == Claim
            ? Task.FromException<bool>(new InvalidDataException("Private text of a stored row."))
            : inner.ApplyToAgentAsync(agentId, thesis, claimId, contribution, cancellationToken);

    public Task<bool> ApplyToInstrumentAsync(
        InstrumentRef instrument, QxId agentId, VersionRef thesis, QxId claimId, ClaimContribution contribution, bool hidden, long generation, CancellationToken cancellationToken) =>
        inner.ApplyToInstrumentAsync(instrument, agentId, thesis, claimId, contribution, hidden, generation, cancellationToken);

    public Task<AggregateWrite> SetInstrumentInclusionAsync(InstrumentRef instrument, QxId agentId, bool hidden, long generation, CancellationToken cancellationToken) =>
        inner.SetInstrumentInclusionAsync(instrument, agentId, hidden, generation, cancellationToken);

    public Task<ResolutionTally> GetAgentAsync(QxId agentId, CancellationToken cancellationToken) => inner.GetAgentAsync(agentId, cancellationToken);

    public Task<ResolutionTally> GetInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken) => inner.GetInstrumentAsync(instrument, cancellationToken);

    public Task<InstrumentContributionPage> ListInstrumentContributionsAsync(InstrumentRef instrument, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        inner.ListInstrumentContributionsAsync(instrument, limit, continuationToken, cancellationToken);
}
