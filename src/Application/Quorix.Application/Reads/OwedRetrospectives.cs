// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Application.Aggregates;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Reads an agent's owed retrospectives, earliest owed first, a bounded number at a time. The earliest are the ones
/// that gate publishing (INV-14), so a bounded read never misses an overdue one that matters more than one it shows.
/// </summary>
/// <remarks>
/// Once the obligation index is complete (<see cref="AggregateFamily.RetrospectiveIndexes"/>) the store's index is
/// read, one range at a time. Until then the legacy read is authoritative: every unreviewed version of the agent is
/// read and ordered here, as before the index existed (<see cref="IThesisStore.ListAwaitingRetrospectiveUnindexedAsync"/>),
/// so a version the rebuild has not indexed yet still gates publishing and is still listed.
/// </remarks>
public sealed class OwedRetrospectives(IThesisStore store, AggregateReadiness readiness)
{
    /// <summary>The most owed retrospectives one read lists or counts.</summary>
    public const int MaxListed = 100;

    private const int PageSize = 50;

    // Marks a continuation token of the legacy read: an offset into the ordered full list.
    private const string LegacyToken = "legacy:";

    /// <summary>
    /// Up to <paramref name="max"/> versions owed at <paramref name="asOf"/>, earliest first, and whether more are owed.
    /// <paramref name="stopAt"/> ends the read early at the first entry it rejects (the list is in owed order).
    /// </summary>
    public async Task<(IReadOnlyList<RetrospectiveDue> Owed, bool More)> ReadAsync(
        QxId agentId, DateTimeOffset asOf, int max, Func<RetrospectiveDue, bool>? stopAt, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        List<RetrospectiveDue> owed = [];
        string? token = null;
        do
        {
            Page<RetrospectiveDue> page = await PageAsync(agentId, asOf, Math.Min(PageSize, max + 1 - owed.Count), token, cancellationToken);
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

    /// <summary>
    /// One page of the versions owed at <paramref name="asOf"/>, earliest first. A page may be short while a token is
    /// returned. A token issued by the other read (the index opened or closed between the two calls) is not resumable:
    /// the list starts over, so entries may repeat but none is skipped.
    /// </summary>
    public async Task<Page<RetrospectiveDue>> PageAsync(QxId agentId, DateTimeOffset asOf, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        bool legacyToken = continuationToken?.StartsWith(LegacyToken, StringComparison.Ordinal) == true;
        if (await readiness.IsReadyAsync(AggregateFamily.RetrospectiveIndexes, cancellationToken))
        {
            return await store.ListAwaitingRetrospectiveAsync(agentId, asOf, limit, legacyToken ? null : continuationToken, cancellationToken);
        }

        int offset = 0;
        if (legacyToken && !int.TryParse(continuationToken.AsSpan(LegacyToken.Length), NumberStyles.None, CultureInfo.InvariantCulture, out offset))
        {
            throw new ArgumentException("The continuation token is not one this list returned.", nameof(continuationToken));
        }

        RetrospectiveDue[] all = [.. (await store.ListAwaitingRetrospectiveUnindexedAsync(agentId, asOf, cancellationToken))
            .OrderBy(d => d.OwedSince)
            .ThenBy(d => d.Thesis.Id.ToString(), StringComparer.Ordinal)
            .ThenBy(d => d.Thesis.Version)];
        int end = Math.Min(all.Length, offset + limit);
        return new Page<RetrospectiveDue>(
            all[Math.Min(offset, all.Length)..end],
            end < all.Length ? LegacyToken + end.ToString(CultureInfo.InvariantCulture) : null);
    }
}
