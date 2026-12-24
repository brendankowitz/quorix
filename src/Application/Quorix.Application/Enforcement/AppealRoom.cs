// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Enforcement;

/// <summary>
/// The room that the appeals of an agent's sanctions still need in its enforcement history. A history over
/// <see cref="EnforcementHistory.MaxActions"/> cannot be read, and then no appeal can be decided.
/// </summary>
public static class AppealRoom
{
    /// <summary>
    /// Whether <paramref name="rows"/> more actions fit, together with those that the appeals of the sanctions in
    /// <paramref name="history"/> can still add: a decision, and before it the appeal if none was filed.
    /// </summary>
    public static bool Fits(IReadOnlyList<EnforcementAction> history, int rows, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(history);
        HashSet<QxId> superseded = [.. history.Where(a => a.Supersedes is not null).Select(a => a.Supersedes!.Value)];
        int owed = history.Where(a => a.Step != SanctionStep.Notice && !superseded.Contains(a.Id)).Sum(a => a.Appeal switch
        {
            AppealState.Requested => 1,
            AppealState.None when a.StartsAt >= now - SanctionPolicy.AppealWindow => 2,
            _ => 0,
        });
        return history.Count + owed + rows <= EnforcementHistory.MaxActions;
    }
}
