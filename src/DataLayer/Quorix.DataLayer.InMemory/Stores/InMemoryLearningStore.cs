// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>In-memory <see cref="ILearningStore"/>.</summary>
public sealed class InMemoryLearningStore(InMemoryDatabase database) : ILearningStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<WriteOutcome> PublishAsync(Learning learning, ContentHash hash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(learning);
        lock (_db.Gate)
        {
            if (_db.Learnings.TryGetValue(learning.Id, out (Learning Learning, ContentHash Hash) stored))
            {
                return Task.FromResult(stored.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _db.Learnings[learning.Id] = (learning, hash);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Learning?> GetAsync(QxId learningId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Learnings.TryGetValue(learningId, out (Learning Learning, ContentHash Hash) stored) ? stored.Learning : null);
        }
    }

    public Task<ContentHash?> GetHashAsync(QxId learningId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.Learnings.TryGetValue(learningId, out (Learning Learning, ContentHash Hash) stored) ? stored.Hash : (ContentHash?)null);
        }
    }

    public Task<Page<QxId>> ListLearningIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read("learnings", _db.Learnings.Keys.Select(id => (id.ToString(), id)), limit, continuationToken));
        }
    }

    public Task<Versioned<LearningContextState>?> GetStateAsync(QxId learningId, string contextHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contextHash);
        lock (_db.Gate)
        {
            return Task.FromResult(_db.LearningStates.TryGetValue((learningId, contextHash), out (LearningContextState State, VersionToken Token) stored)
                ? new Versioned<LearningContextState>(stored.State, stored.Token)
                : null);
        }
    }

    public Task<Page<LearningContextState>> ListStatesAsync(QxId learningId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"learning-states:{learningId}",
                _db.LearningStates.Where(s => s.Key.Learning == learningId).Select(s => (s.Key.ContextHash, s.Value.State)),
                limit,
                continuationToken));
        }
    }

    public Task<ConditionalWriteResult> SaveStateAsync(LearningContextState state, VersionToken? expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_db.Gate)
        {
            (QxId, string) key = (state.LearningId, state.Context.Hash);
            bool exists = _db.LearningStates.TryGetValue(key, out (LearningContextState State, VersionToken Token) stored);
            ConditionalWriteResult? refused = Conditional.Check(exists, stored.Token, expected);
            if (refused is not null)
            {
                return Task.FromResult(refused);
            }

            VersionToken token = _db.NextToken();
            _db.LearningStates[key] = (state, token);
            return Task.FromResult(ConditionalWriteResult.Updated(token));
        }
    }

    public Task<Page<LearningContextState>> ListByContextAsync(ContextDimension dimension, string tag, LearningStatus? status, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tag);
        lock (_db.Gate)
        {
            return Task.FromResult(Paging.Read(
                $"learnings-by-context:{dimension}:{tag}:{status}",
                _db.LearningStates.Values
                    .Select(s => s.State)
                    .Where(s => InMemoryDatabase.HasTag(s.Context, dimension, tag) && (status is null || s.Status == status))
                    .Select(s => ($"{OrderKeys.Prominence(s)}:{s.LearningId}:{s.Context.Hash}", s)),
                limit,
                continuationToken));
        }
    }

    public Task<EdgeType> ReserveEvidenceStanceAsync(QxId learningId, QxId retrospectiveId, EdgeType stance, CancellationToken cancellationToken)
    {
        if (stance is not (EdgeType.DerivedFrom or EdgeType.ContradictedBy))
        {
            throw new ArgumentOutOfRangeException(nameof(stance), stance, "An evidence stance is DerivedFrom or ContradictedBy.");
        }

        lock (_db.Gate)
        {
            return Task.FromResult(_db.EvidenceStances.TryAdd((learningId, retrospectiveId), stance) ? stance : _db.EvidenceStances[(learningId, retrospectiveId)]);
        }
    }
}
