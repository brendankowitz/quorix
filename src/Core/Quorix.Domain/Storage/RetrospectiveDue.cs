// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// A thesis version that owes a retrospective: it expired, a kill criterion was met, or the agent
/// closed the position, and no retrospective of it has been published.
/// </summary>
/// <param name="Thesis">The thesis version.</param>
/// <param name="Trigger">What made the retrospective owed (the earliest trigger when several apply).</param>
/// <param name="OwedSince">When the trigger happened.</param>
public sealed record RetrospectiveDue(VersionRef Thesis, RetroTrigger Trigger, DateTimeOffset OwedSince)
{
    /// <summary>Grace period after the trigger; after it the retrospective is overdue (INV-14).</summary>
    public static readonly TimeSpan GracePeriod = TimeSpan.FromDays(14);

    /// <summary>When the retrospective becomes overdue.</summary>
    public DateTimeOffset DueBy => OwedSince + GracePeriod;

    /// <summary>
    /// True when more than 14 days have passed since the trigger. An agent with any overdue
    /// retrospective cannot publish new theses.
    /// </summary>
    public bool IsOverdueAt(DateTimeOffset at) => at > DueBy;
}
