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
    private int _idPageReads;
    private int _contextPages;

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

    public Task<ContentHash?> GetHashAsync(QxId learningId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_learnings.TryGetValue(learningId, out (Learning Learning, ContentHash Hash) v) ? v.Hash : (ContentHash?)null);
        }
    }

    /// <summary>How many learning ID pages were read.</summary>
    public int IdPageReads => Volatile.Read(ref _idPageReads);

    /// <summary>How many empty pages <see cref="ListLearningIdsAsync"/> still returns before the stored IDs.</summary>
    public int EmptyIdPages { get; set; }

    /// <summary>When set, the first ID page returns at most this many IDs, even if a larger limit was asked.</summary>
    public int? ShortFirstPage { get; set; }

    /// <summary>The limits passed to <see cref="ListLearningIdsAsync"/>, in order.</summary>
    public List<int> RequestedIdLimits { get; } = [];

    public Task<Page<QxId>> ListLearningIdsAsync(int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _idPageReads);
        lock (_gate)
        {
            RequestedIdLimits.Add(limit);
            if (EmptyIdPages > 0 && continuationToken is null or "empty")
            {
                EmptyIdPages--;
                return Task.FromResult(new Page<QxId>([], EmptyIdPages > 0 ? "empty" : "after-empty"));
            }

            string? token = continuationToken == "after-empty" ? null : continuationToken;
            int take = limit;
            if (ShortFirstPage is { } first && token is null)
            {
                take = Math.Min(limit, first);
                ShortFirstPage = null;
            }

            return Task.FromResult(FakePaging.Read(_learnings.Keys.Select(id => (id.ToString(), id)), take, token));
        }
    }

    /// <summary>When set, runs once before the next <see cref="GetStateAsync"/> reads, to interleave another request.</summary>
    public Func<Task>? BeforeNextGetState { get => _beforeNextGetState; set => _beforeNextGetState = value; }

    /// <summary>When set, runs once before the next <see cref="SaveStateAsync"/> writes, to interleave another request.</summary>
    public Func<Task>? BeforeNextSaveState { get => _beforeNextSaveState; set => _beforeNextSaveState = value; }

    /// <summary>When positive, the next that many <see cref="SaveStateAsync"/> calls are refused as if another save won the race.</summary>
    public int RefuseNextSaves { get; set; }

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

    /// <summary>Removes a saved state, as if it had never been saved; for tests.</summary>
    public void ForgetState(QxId learningId, string contextHash)
    {
        lock (_gate)
        {
            _states.Remove((learningId, contextHash));
        }
    }

    public async Task<ConditionalWriteResult> SaveStateAsync(LearningContextState state, VersionToken? expected, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _beforeNextSaveState, null) is { } before)
        {
            await before();
        }

        lock (_gate)
        {
            if (RefuseNextSaves > 0)
            {
                RefuseNextSaves--;
                return ConditionalWriteResult.PreconditionFailed;
            }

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
    // Pages like the stores do; the token is the offset of the next page, as opaque to callers as a real one.
    public Task<Page<LearningContextState>> ListByContextAsync(ContextDimension dimension, string tag, LearningStatus? status, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _contextPages);
        LearningContextState[] matches =
        [
            .. States.Where(s => s.Context[dimension].Contains(tag) && (status is null || s.Status == status))
                .OrderByDescending(s => s.Status == LearningStatus.Adopted).ThenByDescending(s => s.SupportingCount).ThenBy(s => s.LearningId.ToString(), StringComparer.Ordinal),
        ];
        int offset = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        string? next = offset + limit < matches.Length ? (offset + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        return Task.FromResult(new Page<LearningContextState>([.. matches.Skip(offset).Take(limit)], next));
    }

    /// <summary>Pages read by <see cref="ListByContextAsync"/>.</summary>
    public int ContextPagesRead => Volatile.Read(ref _contextPages);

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
