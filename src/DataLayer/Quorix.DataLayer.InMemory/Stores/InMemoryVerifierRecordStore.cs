// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="IVerifierRecordStore"/>.</summary>
public sealed class InMemoryVerifierRecordStore(InMemoryDatabase database) : IVerifierRecordStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task RecordAsync(VerifierMark mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mark);
        lock (_db.Gate)
        {
            _db.VerifierMarks[(mark.AgentId, mark.Right is not null, mark.At, mark.ClaimId)] = mark.Right ?? false;
            return Task.CompletedTask;
        }
    }

    public Task<IReadOnlyList<VerifierMark>> ListScoredAsync(QxId agentId, int limit, CancellationToken cancellationToken) => ListAsync(agentId, true, limit);

    public Task<IReadOnlyList<VerifierMark>> ListMissedAsync(QxId agentId, int limit, CancellationToken cancellationToken) => ListAsync(agentId, false, limit);

    private Task<IReadOnlyList<VerifierMark>> ListAsync(QxId agentId, bool scored, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_db.Gate)
        {
            return Task.FromResult<IReadOnlyList<VerifierMark>>([.. _db.VerifierMarks
                .Where(m => m.Key.Agent == agentId && m.Key.Scored == scored)
                .OrderByDescending(m => m.Key.At)
                .ThenBy(m => m.Key.Claim)
                .Take(limit)
                .Select(m => new VerifierMark(agentId, m.Key.Claim, m.Key.At, scored ? m.Value : null))]);
        }
    }
}
