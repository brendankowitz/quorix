// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>An accuracy store in which the scores of one agent can fail, as when a stored one does not read.</summary>
internal sealed class FailingAccuracyStore : IAttestationAccuracyStore
{
    private readonly InMemoryAttestationAccuracyStore _inner = new(new InMemoryDatabase());

    /// <summary>The agent whose scores fail.</summary>
    public QxId? Agent { get; set; }

    /// <summary>What they fail with.</summary>
    public Exception Failure { get; set; } = new InvalidDataException("Private text of a stored row.");

    public Task<AggregateWrite> ApplyAsync(QxId agentId, QxId claimId, bool right, CancellationToken cancellationToken) =>
        agentId == Agent ? Task.FromException<AggregateWrite>(Failure) : _inner.ApplyAsync(agentId, claimId, right, cancellationToken);

    public Task<AttestationAccuracy> GetAsync(QxId agentId, CancellationToken cancellationToken) => _inner.GetAsync(agentId, cancellationToken);
}
