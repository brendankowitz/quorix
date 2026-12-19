// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests;

/// <summary>Test helpers that read a paged thesis-store list to its end.</summary>
internal static class ThesisStoreReads
{
    /// <summary>Every version owed at <paramref name="asOf"/>, earliest first, read a few at a time.</summary>
    public static async Task<IReadOnlyList<RetrospectiveDue>> AllAwaitingAsync(this IThesisStore store, QxId agentId, DateTimeOffset asOf, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        List<RetrospectiveDue> all = [];
        string? token = null;
        do
        {
            Page<RetrospectiveDue> page = await store.ListAwaitingRetrospectiveAsync(agentId, asOf, 2, token, cancellationToken);
            all.AddRange(page.Items);
            token = page.ContinuationToken;
        }
        while (token is not null);
        return all;
    }
}
