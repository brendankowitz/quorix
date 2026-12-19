// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeLearningStore : ILearningStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<QxId, (Learning Learning, ContentHash Hash)> _learnings = [];
    private readonly Dictionary<(QxId, string), Versioned<LearningContextState>> _states = [];
    private readonly Dictionary<(QxId, QxId), EdgeType> _stances = [];

    public IReadOnlyCollection<LearningContextState> States { get { lock (_gate) { return [.. _states.Values.Select(v => v.Value)]; } } }

    public Task<WriteOutcome> PublishAsync(Learning learning, ContentHash hash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_learnings.TryGetValue(learning.Id, out (Learning Learning, ContentHash Hash) existing))
            {
                return Task.FromResult(existing.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _learnings[learning.Id] = (learning, hash);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Learning?> GetAsync(QxId learningId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_learnings.TryGetValue(learningId, out (Learning Learning, ContentHash Hash) v) ? v.Learning : null);
        }
    }

    /// <summary>When set, runs once before the next <see cref="GetStateAsync"/> reads, to interleave another request.</summary>
    public Func<Task>? BeforeNextGetState { get => _beforeNextGetState; set => _beforeNextGetState = value; }

    /// <summary>When set, runs once before the next <see cref="SaveStateAsync"/> writes, to interleave another request.</summary>
    public Func<Task>? BeforeNextSaveState { get => _beforeNextSaveState; set => _beforeNextSaveState = value; }

    private Func<Task>? _beforeNextGetState;
    private Func<Task>? _beforeNextSaveState;

    public async Task<Versioned<LearningContextState>?> GetStateAsync(QxId learningId, string contextHash, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _beforeNextGetState, null) is { } before)
        {
            await before();
        }

        lock (_gate)
        {
            return _states.GetValueOrDefault((learningId, contextHash));
        }
    }

    public Task<Page<LearningContextState>> ListStatesAsync(QxId learningId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<LearningContextState>([.. States.Where(s => s.LearningId == learningId)], null));

    public async Task<ConditionalWriteResult> SaveStateAsync(LearningContextState state, VersionToken? expected, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _beforeNextSaveState, null) is { } before)
        {
            await before();
        }

        lock (_gate)
        {
            (QxId, string) key = (state.LearningId, state.Context.Hash);
            bool exists = _states.TryGetValue(key, out Versioned<LearningContextState>? current);
            if ((expected is null && exists) || (expected is { } token && (!exists || current!.Version != token)))
            {
                return exists ? ConditionalWriteResult.PreconditionFailed : ConditionalWriteResult.NotFound;
            }

            VersionToken next = VersionCounter.Next();
            _states[key] = new Versioned<LearningContextState>(state, next);
            return ConditionalWriteResult.Updated(next);
        }
    }

    // Most prominent first, as the stores order it: adopted first, then more supporting retrospectives.
    public Task<Page<LearningContextState>> ListByContextAsync(ContextDimension dimension, string tag, LearningStatus? status, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<LearningContextState>(
            [.. States.Where(s => s.Context[dimension].Contains(tag) && (status is null || s.Status == status)).OrderByDescending(s => s.Status == LearningStatus.Adopted).ThenByDescending(s => s.SupportingCount)],
            null));

    public Task<EdgeType> ReserveEvidenceStanceAsync(QxId learningId, QxId retrospectiveId, EdgeType stance, CancellationToken cancellationToken)
    {
        if (stance is not (EdgeType.DerivedFrom or EdgeType.ContradictedBy))
        {
            throw new ArgumentOutOfRangeException(nameof(stance), stance, "An evidence stance is DerivedFrom or ContradictedBy.");
        }

        lock (_gate)
        {
            return Task.FromResult(_stances.TryAdd((learningId, retrospectiveId), stance) ? stance : _stances[(learningId, retrospectiveId)]);
        }
    }
}
