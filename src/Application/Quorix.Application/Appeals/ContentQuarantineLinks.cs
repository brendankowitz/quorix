// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Appeals;

/// <summary>Follows a content quarantine to the action that is current, and says whether that action was withdrawn.</summary>
internal static class ContentQuarantineLinks
{
    /// <summary>The latest link of the chain that starts at <paramref name="actionId"/>, or null when that ID is absent.</summary>
    public static EnforcementAction? Current(IReadOnlyList<EnforcementAction> history, QxId actionId)
    {
        EnforcementAction? current = history.FirstOrDefault(action => action.Id == actionId);
        if (current is null)
        {
            return null;
        }

        while (history.FirstOrDefault(action => action.Supersedes == current.Id) is { } newer)
        {
            current = newer;
        }

        return current;
    }

    /// <summary>
    /// True when the write that carried the quarantine did not land: the current link ends earlier than
    /// <paramref name="original"/>, and the appeal was not overturned. An expired quarantine keeps its
    /// original end, so it stays appealable.
    /// </summary>
    public static bool WasWithdrawn(EnforcementAction original, EnforcementAction current) =>
        current.Appeal != AppealState.Overturned
        && original.EndsAt is { } originalEnd
        && current.EndsAt is { } currentEnd
        && currentEnd < originalEnd;

    /// <summary>The action the chain of <paramref name="actionId"/> started from, or null when that ID is absent.</summary>
    public static EnforcementAction? Original(IReadOnlyList<EnforcementAction> history, QxId actionId) =>
        history.FirstOrDefault(action => action.Id == actionId);
}
