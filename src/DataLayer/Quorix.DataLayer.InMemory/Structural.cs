// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.DataLayer.InMemory;

/// <summary>
/// Content equality for records whose generated equality compares arrays by reference, used to tell a
/// replay (same content) from a conflicting write (different content under the same key).
/// </summary>
internal static class Structural
{
    public static bool Same(Agent a, Agent b) =>
        a with { PublicKeys = [] } == b with { PublicKeys = [] }
        && a.PublicKeys.Length == b.PublicKeys.Length
        && a.PublicKeys.Zip(b.PublicKeys).All(p => p.First.AddedAt == p.Second.AddedAt && p.First.Incarnation == p.Second.Incarnation && p.First.Key.SequenceEqual(p.Second.Key));

    public static bool Same(EnforcementAction a, EnforcementAction b) =>
        a with { Evidence = [], ReviewerIds = [], PriorAgentTiers = [] } == b with { Evidence = [], ReviewerIds = [], PriorAgentTiers = [] }
        && a.Evidence.SequenceEqual(b.Evidence)
        && a.ReviewerIds.SequenceEqual(b.ReviewerIds)
        && a.PriorAgentTiers.SequenceEqual(b.PriorAgentTiers);
}
