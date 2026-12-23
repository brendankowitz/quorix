// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Enforcement;

/// <summary>
/// The notice an author agent gets when a moderator removes its content. Its evidence is the removed node followed
/// by the removal itself (<c>ea_…</c>), which is how the agent and its owner find the removal to appeal. The notice
/// is never rewritten: whether it still stands is read from the removal each time, so an overturned removal takes
/// its notice out of force with no second write, and both stay in the history.
/// </summary>
public static class RemovalNotices
{
    /// <summary>The evidence of the notice for the removal <paramref name="removalId"/> of <paramref name="node"/>.</summary>
    public static ImmutableArray<NodeRef> Evidence(NodeRef node, QxId removalId) => [node, new NodeRef(NodeType.EnforcementAction, removalId)];

    /// <summary>The removed node and the removal a notice is about, or null when the action is not such a notice.</summary>
    public static (NodeRef Node, QxId RemovalId)? RemovalOf(EnforcementAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action is { Step: SanctionStep.Notice, Evidence: [{ } node, { Type: NodeType.EnforcementAction } removal] }
            ? (node, removal.Id)
            : null;
    }

    /// <summary>
    /// The latest link of the removal a notice is about, or null when <paramref name="notice"/> is about no removal
    /// or the removal is not recorded.
    /// </summary>
    public static async Task<EnforcementAction?> RemovalAsync(EnforcementHistoryReader histories, EnforcementAction notice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(histories);
        if (RemovalOf(notice) is not var (node, removalId))
        {
            return null;
        }

        IReadOnlyList<EnforcementAction> history = await histories.ReadAllAsync(node, cancellationToken);
        EnforcementAction? current = history.FirstOrDefault(a => a.Id == removalId);
        while (current is not null && history.FirstOrDefault(a => a.Supersedes == current.Id) is { } newer)
        {
            current = newer;
        }

        return current;
    }

    /// <summary>
    /// False only for a notice about a removal that an appeal overturned. Every other action, and a notice whose
    /// removal cannot be found, stands.
    /// </summary>
    public static async Task<bool> StandsAsync(EnforcementHistoryReader histories, EnforcementAction action, CancellationToken cancellationToken) =>
        await RemovalAsync(histories, action, cancellationToken) is not { Appeal: AppealState.Overturned };
}
