// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Reads;

/// <summary>
/// The attesters' reports one request may still list, over all the claims it reads, and how many it may still look at:
/// each costs several storage reads for its author's standing, whether it can be shown or not. Not thread-safe; a
/// request reads its claims one after another, as its caches need (<see cref="ReadVisibility"/>).
/// </summary>
/// <param name="reports">The reports the whole request may list; 0 lists none.</param>
public sealed class ReportBudget(int reports)
{
    /// <summary>How many reports a request looks at per report it may list, at most: hidden ones leave their place to others.</summary>
    public const int CandidatesPerReport = 4;

    private int _reports = reports;
    private int _candidates = reports * CandidatesPerReport;

    /// <summary>An even share of what is left for the next of <paramref name="claims"/> claims, rounded up; what it leaves goes to those after it.</summary>
    internal int Share(int claims) => (_reports + Math.Max(claims, 1) - 1) / Math.Max(claims, 1);

    /// <summary>How many more reports to read for <paramref name="places"/> free places on a list.</summary>
    internal int Room(int places) => Math.Min(places, _candidates);

    /// <summary>Counts one report looked at, and listed when <paramref name="shown"/>.</summary>
    internal void Spend(bool shown)
    {
        _candidates--;
        _reports -= shown ? 1 : 0;
    }
}
