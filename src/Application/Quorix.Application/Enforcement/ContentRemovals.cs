// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Standing;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Enforcement;

/// <summary>Reads whether a moderator's removal of one node stands.</summary>
public static class ContentRemovals
{
    /// <summary>True while a content removal in <paramref name="history"/> (one node's whole history) is in force at <paramref name="at"/>.</summary>
    public static bool InForce(IEnumerable<EnforcementAction> history, DateTimeOffset at) =>
        StandingPolicy.InForce(history, at).Any(a => a.Step == SanctionStep.ContentRemoval);
}
