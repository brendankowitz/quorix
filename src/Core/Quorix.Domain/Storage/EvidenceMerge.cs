// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>The rule every <see cref="ILearningEvidenceStore"/> applies to a decision about evidence it already holds.</summary>
public static class EvidenceMerge
{
    /// <summary>
    /// What applying <paramref name="incoming"/> over <paramref name="stored"/> does: <see cref="AggregateWrite.Inconsistent"/>
    /// when an immutable detail differs; <see cref="AggregateWrite.Stale"/> for an older generation, or the same generation
    /// deciding the other way; <see cref="AggregateWrite.Unchanged"/> for the same decision; otherwise
    /// <see cref="AggregateWrite.Applied"/> (a later generation, which replaces the stored decision whether or not it
    /// changes what counts, so an older one is refused from then on).
    /// </summary>
    public static AggregateWrite Decide(EvidenceDecision stored, EvidenceDecision incoming)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(incoming);
        if (!stored.SameEvidence(incoming))
        {
            return AggregateWrite.Inconsistent;
        }

        if (incoming.Generation < stored.Generation || (incoming.Generation == stored.Generation && incoming.Counted != stored.Counted))
        {
            return AggregateWrite.Stale;
        }

        return incoming.Generation == stored.Generation ? AggregateWrite.Unchanged : AggregateWrite.Applied;
    }
}
