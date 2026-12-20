// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Reads an agent's owed retrospectives from the store's obligation index (<see cref="IThesisStore.ListAwaitingRetrospectiveAsync"/>),
/// earliest owed first, a bounded number at a time.
/// </summary>
public sealed class OwedRetrospectives(IThesisStore store)
{
    /// <summary>The most owed retrospectives one read lists or counts.</summary>
    public const int MaxListed = 100;

    private const int PageSize = 50;

    /// <summary>
    /// Up to <paramref name="max"/> versions owed at <paramref name="asOf"/>, earliest first, and whether more are owed.
    /// A version whose obligation moved earlier while the index was read can be met twice; it is listed once.
    /// </summary>
    public async Task<(IReadOnlyList<RetrospectiveDue> Owed, bool More)> ReadAsync(QxId agentId, DateTimeOffset asOf, int max, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 1);
        List<RetrospectiveDue> owed = [];
        string? token = null;
        do
        {
            Page<RetrospectiveDue> page = await store.ListAwaitingRetrospectiveAsync(agentId, asOf, Math.Min(PageSize, max + 1 - owed.Count), token, cancellationToken);
            foreach (RetrospectiveDue due in page.Items)
            {
                if (owed.Exists(d => d.Thesis == due.Thesis))
                {
                    continue;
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
    /// Up to <paramref name="max"/> versions overdue at <paramref name="now"/> (<see cref="RetrospectiveDue.IsOverdueAt"/>):
    /// the index is read only up to the last instant an obligation can have begun and be overdue now, so every version
    /// listed is overdue and the read never depends on where in the index a version whose obligation moved sits.
    /// </summary>
    public async Task<IReadOnlyList<RetrospectiveDue>> ReadOverdueAsync(QxId agentId, DateTimeOffset now, int max, CancellationToken cancellationToken)
    {
        DateTimeOffset lastOverdueStart = now - RetrospectiveDue.GracePeriod - TimeSpan.FromTicks(1);
        (IReadOnlyList<RetrospectiveDue> owed, _) = await ReadAsync(agentId, lastOverdueStart, max, cancellationToken);
        return [.. owed.Where(d => d.IsOverdueAt(now))];
    }
}
