// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Appeals;

/// <summary>
/// Follows a sanction's supersedes chain to its first and its current link, and says whether a content quarantine
/// was withdrawn. Every method works on a history the caller has read, so one read serves all of them.
/// </summary>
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
    /// original end, so it stays appealable; <see cref="WithdrawnEnd"/> keeps a late withdrawal distinct from it.
    /// </summary>
    public static bool WasWithdrawn(EnforcementAction original, EnforcementAction current) =>
        current.Appeal != AppealState.Overturned
        && original.EndsAt is { } originalEnd
        && current.EndsAt is { } currentEnd
        && currentEnd < originalEnd;

    /// <summary>
    /// The end a withdrawal at <paramref name="now"/> records: now, but always before the original end, because
    /// that is how <see cref="WasWithdrawn"/> tells it from a quarantine that ran out. A replay delayed past the
    /// original end records the last tick before it, and one whose clock is behind the start records the start.
    /// </summary>
    public static DateTimeOffset WithdrawnEnd(EnforcementAction original, DateTimeOffset now)
    {
        DateTimeOffset end = original.EndsAt is { } originalEnd && originalEnd <= now ? originalEnd.AddTicks(-1) : now;
        return end < original.StartsAt ? original.StartsAt : end;
    }

    /// <summary>
    /// The version and hash of the write a quarantine holds: those of its current link, or of the original
    /// action where a link recorded none. The owner's list, the moderator read and the decision all ask
    /// <see cref="ContentAuthors"/> about this same write.
    /// </summary>
    public static (int? Version, ContentHash? Hash) HeldWrite(EnforcementAction original, EnforcementAction current) =>
        (current.SubjectVersion ?? original.SubjectVersion, current.SubjectHash ?? original.SubjectHash);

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
