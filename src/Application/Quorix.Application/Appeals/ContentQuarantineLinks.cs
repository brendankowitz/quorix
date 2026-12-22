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
    /// True when the write that carried the quarantine did not land: a successor ended it early, and no appeal decided it.
    /// An expired quarantine that was never withdrawn is still the original action, so it stays appealable.
    /// </summary>
    public static bool WasWithdrawn(EnforcementAction current, DateTimeOffset now) =>
        current.Appeal == AppealState.None && current.Supersedes is not null && !current.IsInForceAt(now);
}
