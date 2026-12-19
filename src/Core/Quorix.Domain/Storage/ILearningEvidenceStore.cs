// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// The bounded aggregate of each learning's evidence per context: one decision per linked retrospective (counted or
/// not, at the contributor's visibility generation), the tally of what counts, and the counted retrospectives listed
/// newest first per stance. A projection maintained when evidence is linked and on each ban or overturn of a
/// contributor (through the visibility walk), and rebuilt by applying every link again.
/// Storage contract: in the learning's own partition, one decision row per retrospective, one tally row per context,
/// one multiplicity row per distinct owner, instrument and period counted, and one listing row per counted
/// retrospective; every change is one transaction conditional on the tally row as read.
/// </summary>
public interface ILearningEvidenceStore
{
    /// <summary>
    /// Records <paramref name="decision"/> and updates the context's tally and listings to match, in one transaction.
    /// A new retrospective is added; a stored one changes only for a later generation. A decision of an older
    /// generation, or of the same generation deciding the other way, is <see cref="AggregateWrite.Stale"/>; the same
    /// decision again is <see cref="AggregateWrite.Unchanged"/>; one whose immutable details differ from the stored
    /// decision (another stance, owner, instrument, period, time or context) is <see cref="AggregateWrite.Inconsistent"/>
    /// and changes nothing.
    /// </summary>
    Task<AggregateWrite> ApplyAsync(EvidenceDecision decision, CancellationToken cancellationToken);

    /// <summary>The stored decision for a retrospective linked to the learning, or null.</summary>
    Task<EvidenceDecision?> GetDecisionAsync(QxId learningId, QxId retrospectiveId, CancellationToken cancellationToken);

    /// <summary>
    /// The learning's tally in one context as of <paramref name="asOf"/>: counted evidence dated later (written by a
    /// replica whose clock runs ahead) is left out until its time, exactly as <see cref="LearningEvidenceTally.Of(IEnumerable{EvidenceDecision}, DateTimeOffset)"/>
    /// leaves it out. One point read when no counted evidence is dated after <paramref name="asOf"/>; otherwise also
    /// reads that evidence and its keys. Null when no evidence there was ever recorded.
    /// </summary>
    Task<LearningEvidenceTally?> GetTallyAsync(QxId learningId, string contextHash, DateTimeOffset asOf, CancellationToken cancellationToken);

    /// <summary>
    /// What the learning aggregates rebuild found for the learning (<see cref="MarkRebuiltAsync"/>): null before it
    /// reached the learning; true once it recorded every evidence link, so the tallies are complete from then on (every
    /// later link is recorded as it is made); false when the learning's links conflict (one retrospective linked with
    /// both stances), so its tallies are not to be trusted. Kept with the tallies, so dropping them drops the mark.
    /// </summary>
    Task<bool?> GetRebuiltAsync(QxId learningId, CancellationToken cancellationToken);

    /// <summary>Records what the rebuild found for the learning (<see cref="GetRebuiltAsync"/>); the last call wins.</summary>
    Task MarkRebuiltAsync(QxId learningId, bool consistent, CancellationToken cancellationToken);

    /// <summary>One page of the context hashes the learning has a tally in, in a stable order.</summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<string>> ListContextsAsync(QxId learningId, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// The counted retrospectives of one stance (<see cref="EdgeType.DerivedFrom"/> or <see cref="EdgeType.ContradictedBy"/>)
    /// in one context, newest evidence first.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not one this list returned.</exception>
    Task<Page<CountedEvidence>> ListCountedAsync(QxId learningId, string contextHash, EdgeType stance, int limit, string? continuationToken, CancellationToken cancellationToken);
}
