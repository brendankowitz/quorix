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

        HashSet<QxId> seen = [current.Id];
        while (history.FirstOrDefault(action => action.Supersedes == current.Id) is { } newer)
        {
            if (!seen.Add(newer.Id))
            {
                throw new InvalidOperationException($"The enforcement history for {actionId} loops.");
            }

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

    /// <summary>The first action of the chain that contains <paramref name="actionId"/>, or null when that ID is absent.</summary>
    public static EnforcementAction? Original(IReadOnlyList<EnforcementAction> history, QxId actionId)
    {
        EnforcementAction? current = history.FirstOrDefault(action => action.Id == actionId);
        if (current is null)
        {
            return null;
        }

        HashSet<QxId> seen = [current.Id];
        while (current.Supersedes is { } previous)
        {
            if (history.FirstOrDefault(action => action.Id == previous) is not { } earlier)
            {
                return current;
            }

            if (!seen.Add(earlier.Id))
            {
                throw new InvalidOperationException($"The enforcement history for {actionId} loops.");
            }

            current = earlier;
        }

        return current;
    }
}
