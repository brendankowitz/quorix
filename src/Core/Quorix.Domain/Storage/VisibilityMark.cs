// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// One recovery obligation in <see cref="IVisibilityOutbox"/>: the visibility of <paramref name="Subject"/> (an
/// owner, agent, thesis or retrospective) must be recomputed because of <paramref name="Cause"/>, or for no
/// particular action when it is null (an operator recompute, a rebuild, or a reconciliation that kept changing).
/// Keyed by subject and cause, so obligations for different actions never settle each other.
/// <paramref name="Generation"/> changes on every mark: a walk settles the obligation only at the generation it
/// was started for, so a re-mark made while it ran is left for a later walk. A settled obligation's row is
/// deleted, so a new row starts from a random generation rather than from 1: a late duplicate of a walk that
/// settled an earlier row of the same key cannot settle the new one.
/// </summary>
public sealed record VisibilityMark(NodeRef Subject, VisibilityCause? Cause, long Generation)
{
    /// <summary>The generation of a new obligation row: random, positive, and far from overflowing when increased.</summary>
    public static long FirstGeneration() => Random.Shared.NextInt64(1, long.MaxValue / 2);
}
