// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Reads an agent's owed retrospectives from the store's obligation index, earliest owed first, a bounded number at a
/// time. The earliest are the ones that gate publishing (INV-14), so a bounded read never misses an overdue one that
/// matters more than one it shows.
/// </summary>
public static class OwedRetrospectives
{
    /// <summary>The most owed retrospectives one read lists or counts.</summary>
    public const int MaxListed = 100;

    private const int PageSize = 50;

    /// <summary>
    /// Up to <paramref name="max"/> versions owed at <paramref name="asOf"/>, earliest first, and whether more are owed.
    /// <paramref name="stopAt"/> ends the read early at the first entry it rejects (the list is in owed order).
    /// </summary>
    public static async Task<(IReadOnlyList<RetrospectiveDue> Owed, bool More)> ReadAsync(
        IThesisStore store, QxId agentId, DateTimeOffset asOf, int max, Func<RetrospectiveDue, bool>? stopAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        List<RetrospectiveDue> owed = [];
        string? token = null;
        do
        {
            Page<RetrospectiveDue> page = await store.ListAwaitingRetrospectiveAsync(agentId, asOf, Math.Min(PageSize, max + 1 - owed.Count), token, cancellationToken);
            foreach (RetrospectiveDue due in page.Items)
            {
                if (stopAt?.Invoke(due) == true)
                {
                    return (owed, false);
                }

                if (owed.Count == max)
                {
                    return (owed, true);
                }

                owed.Add(due);
            }

            token = page.ContinuationToken;
        }
        while (token is not null);
        return (owed, false);
    }
}
