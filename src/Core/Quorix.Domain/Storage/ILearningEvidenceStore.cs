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
    /// The learning's completeness mark: null when nothing vouched for its tallies (they are then not authoritative,
    /// whatever the family's readiness); consistent once the learning aggregates rebuild recorded every evidence link,
    /// or the learning was proposed with its tallies complete, in the reset epoch the mark carries; not consistent when
    /// they are in doubt (a link or the rebuild found a retrospective linked with both stances, or the rebuild failed
    /// on the learning). Kept with the tallies, so clearing the aggregates clears the mark.
    /// </summary>
    Task<LearningMark?> GetMarkAsync(QxId learningId, CancellationToken cancellationToken);

    /// <summary>
    /// Marks the learning's tallies in doubt as found at <paramref name="at"/>. Always written: only
    /// <see cref="MarkConsistentAsync"/> from a verification begun after it clears it.
    /// </summary>
    Task MarkInconsistentAsync(QxId learningId, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    /// Marks the learning's tallies complete in reset epoch <paramref name="epoch"/>, unless they were marked in doubt
    /// at or after <paramref name="verifiedSince"/>, when the verification behind this call began: a doubt found while it
    /// ran, which it may not have seen, is kept. Pass <see cref="DateTimeOffset.MinValue"/> to never replace a doubt. A
    /// consistent mark of a later epoch is kept too, so a delayed write from before a reset never downgrades the mark a
    /// pass after it wrote. Returns true when the stored mark is now consistent in <paramref name="epoch"/>. Conditional
    /// on the mark read, so a concurrent doubt is never overwritten.
    /// </summary>
    Task<bool> MarkConsistentAsync(QxId learningId, DateTimeOffset verifiedSince, long epoch, CancellationToken cancellationToken);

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
