// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IAttestationAccuracyStore"/>: the scores, totalled on read.</summary>
public sealed class InMemoryAttestationAccuracyStore(InMemoryDatabase database) : IAttestationAccuracyStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<AggregateWrite> ApplyAsync(QxId agentId, QxId claimId, bool right, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.AttestationScores.TryGetValue((agentId, claimId), out bool stored) && stored == right)
            {
                return Task.FromResult(AggregateWrite.Unchanged);
            }

            _db.AttestationScores[(agentId, claimId)] = right;
            return Task.FromResult(AggregateWrite.Applied);
        }
    }

    public Task<AttestationAccuracy> GetAsync(QxId agentId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            bool[] scores = [.. _db.AttestationScores.Where(s => s.Key.Agent == agentId).Select(s => s.Value)];
            return Task.FromResult(new AttestationAccuracy(scores.Length, scores.Count(right => right)));
        }
    }
}
