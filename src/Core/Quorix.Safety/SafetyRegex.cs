// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety;

/// <summary>Settings shared by every safety pattern.</summary>
public static class SafetyRegex
{
    /// <summary>
    /// Per-match timeout of the safety patterns, a last-resort net rather than the defence: every pattern is
    /// linear in its input (bounded repeats, run-anchored lookarounds), and a scaling test holds them to it.
    /// A timeout refuses the write (the safety step fails closed), so it must not fire on honest text when a
    /// replica is busy. The largest field takes a few milliseconds per pattern on an idle core and tens under
    /// heavy contention; one second leaves more than tenfold headroom while still bounding a pattern that
    /// regresses to quadratic. It is a constant because source-generated patterns bake their timeout in.
    /// </summary>
    public const int TimeoutMilliseconds = 1000;
}
