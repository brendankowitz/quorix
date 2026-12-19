// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory.Stores;

/// <summary>
/// In-memory <see cref="ILearningEvidenceStore"/>: it keeps the decisions and computes each tally from them
/// (<see cref="LearningEvidenceTally.Of(IEnumerable{EvidenceDecision}, DateTimeOffset)"/>), the reference the Azure store's incremental tally is tested against.
/// </summary>
public sealed class InMemoryLearningEvidenceStore(InMemoryDatabase database) : ILearningEvidenceStore
{
    private readonly InMemoryDatabase _db = database ?? throw new ArgumentNullException(nameof(database));

    public Task<AggregateWrite> ApplyAsync(EvidenceDecision decision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        lock (_db.Gate)
        {
            (QxId, QxId) key = (decision.LearningId, decision.RetrospectiveId);
            if (!_db.EvidenceDecisions.TryGetValue(key, out EvidenceDecision? stored))
            {
                _db.EvidenceDecisions[key] = decision;
                return Task.FromResult(AggregateWrite.Applied);
            }

            AggregateWrite result = EvidenceMerge.Decide(stored, decision);
            if (result == AggregateWrite.Applied)
            {
                _db.EvidenceDecisions[key] = decision;
            }

            return Task.FromResult(result);
        }
    }

    public Task<EvidenceDecision?> GetDecisionAsync(QxId learningId, QxId retrospectiveId, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            return Task.FromResult(_db.EvidenceDecisions.GetValueOrDefault((learningId, retrospectiveId)));
        }
    }

    /// <summary>
    /// When set, every read of a tally, a mark or a counted list throws it, as reads of a deleted table do while an
    /// aggregates reset is clearing; for tests.
    /// </summary>
    public Exception? ReadFault { get; set; }

    /// <summary>How many tallies, marks and counted lists were read, for tests.</summary>
    public int Reads => Volatile.Read(ref _reads);

    private int _reads;

    public Task<LearningEvidenceTally?> GetTallyAsync(QxId learningId, string contextHash, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        ThrowIfFaulted();
        lock (_db.Gate)
        {
            EvidenceDecision[] here = [.. InContext(learningId, contextHash)];
            return Task.FromResult(here.Length == 0 ? null : LearningEvidenceTally.Of(here, asOf));
        }
    }

    public Task<LearningMark?> GetMarkAsync(QxId learningId, CancellationToken cancellationToken)
    {
        ThrowIfFaulted();
        lock (_db.Gate)
        {
            return Task.FromResult(_db.RebuiltLearnings.TryGetValue(learningId, out (bool Consistent, DateTimeOffset At, long Epoch) mark)
                ? new LearningMark(mark.Consistent, mark.Epoch)
                : null);
        }
    }

    public Task MarkInconsistentAsync(QxId learningId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            DateTimeOffset raised = _db.RebuiltLearnings.TryGetValue(learningId, out (bool Consistent, DateTimeOffset At, long Epoch) mark) && !mark.Consistent && mark.At > at ? mark.At : at;
            _db.RebuiltLearnings[learningId] = (false, raised, 0);
            return Task.CompletedTask;
        }
    }

    public Task<bool> MarkConsistentAsync(QxId learningId, DateTimeOffset verifiedSince, long epoch, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            if (_db.RebuiltLearnings.TryGetValue(learningId, out (bool Consistent, DateTimeOffset At, long Epoch) mark)
                && ((!mark.Consistent && mark.At >= verifiedSince) || (mark.Consistent && mark.Epoch > epoch)))
            {
                // A doubt this verification may not have seen, or a mark of a later epoch: never downgraded.
                return Task.FromResult(false);
            }

            _db.RebuiltLearnings[learningId] = (true, DateTimeOffset.MinValue, epoch);
            return Task.FromResult(true);
        }
    }

    public Task<Page<string>> ListContextsAsync(QxId learningId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        lock (_db.Gate)
        {
            IEnumerable<(string, string)> contexts = _db.EvidenceDecisions.Values
                .Where(d => d.LearningId == learningId)
                .Select(d => d.ContextHash)
                .Distinct(StringComparer.Ordinal)
                .Select(h => (h, h));
            return Task.FromResult(Paging.Read($"evidence-contexts:{learningId}", contexts, limit, continuationToken));
        }
    }

    public Task<Page<CountedEvidence>> ListCountedAsync(QxId learningId, string contextHash, EdgeType stance, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ThrowIfFaulted();
        lock (_db.Gate)
        {
            IEnumerable<(string, CountedEvidence)> counted = InContext(learningId, contextHash)
                .Where(d => d.Counted && d.Stance == stance)
                .Select(d => (
                    string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.MaxValue.UtcTicks - d.At.UtcTicks:D19}:{d.RetrospectiveId}"),
                    new CountedEvidence(d.RetrospectiveId, d.At)));
            return Task.FromResult(Paging.Read($"evidence:{learningId}:{contextHash}:{(int)stance}", counted, limit, continuationToken));
        }
    }

    private IEnumerable<EvidenceDecision> InContext(QxId learningId, string contextHash) =>
        _db.EvidenceDecisions.Values.Where(d => d.LearningId == learningId && d.ContextHash == contextHash);

    private void ThrowIfFaulted()
    {
        Interlocked.Increment(ref _reads);
        if (ReadFault is { } fault)
        {
            throw fault;
        }
    }
}
