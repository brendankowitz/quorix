// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>
/// An <see cref="ILearningEvidenceStore"/> over <paramref name="inner"/> (read when first called) whose counted list of
/// <see cref="EmptyContext"/> and <see cref="EmptyStance"/> first answers with <see cref="EmptyPages"/> empty pages, each
/// with a token that continues the run, as a table scan may; every other call goes to the inner store.
/// </summary>
internal sealed class EmptyCountedPagesEvidenceStore(Func<ILearningEvidenceStore> inner) : ILearningEvidenceStore
{
    private const string Prefix = "empty:";
    private int _countedReads;

    public string? EmptyContext { get; set; }

    public EdgeType EmptyStance { get; set; } = EdgeType.DerivedFrom;

    public int EmptyPages { get; set; }

    /// <summary>How many counted pages of that context and stance were read.</summary>
    public int CountedReads => Volatile.Read(ref _countedReads);

    public Task<AggregateWrite> ApplyAsync(EvidenceDecision decision, CancellationToken cancellationToken) => inner().ApplyAsync(decision, cancellationToken);

    public Task<EvidenceDecision?> GetDecisionAsync(QxId learningId, QxId retrospectiveId, CancellationToken cancellationToken) =>
        inner().GetDecisionAsync(learningId, retrospectiveId, cancellationToken);

    public Task<LearningEvidenceTally?> GetTallyAsync(QxId learningId, string contextHash, DateTimeOffset asOf, CancellationToken cancellationToken) =>
        inner().GetTallyAsync(learningId, contextHash, asOf, cancellationToken);

    public Task<Page<string>> ListContextsAsync(QxId learningId, int limit, string? continuationToken, CancellationToken cancellationToken) =>
        inner().ListContextsAsync(learningId, limit, continuationToken, cancellationToken);

    public Task<Page<CountedEvidence>> ListCountedAsync(QxId learningId, string contextHash, EdgeType stance, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        if (contextHash != EmptyContext || stance != EmptyStance)
        {
            return inner().ListCountedAsync(learningId, contextHash, stance, limit, continuationToken, cancellationToken);
        }

        Interlocked.Increment(ref _countedReads);
        int served = continuationToken is { } token && token.StartsWith(Prefix, StringComparison.Ordinal) ? int.Parse(token[Prefix.Length..], CultureInfo.InvariantCulture) : 0;
        return served < EmptyPages
            ? Task.FromResult(new Page<CountedEvidence>([], Prefix + (served + 1).ToString(CultureInfo.InvariantCulture)))
            : inner().ListCountedAsync(learningId, contextHash, stance, limit, null, cancellationToken);
    }
}
