// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing;

/// <summary>Runs a claim's recount to its end, as the aggregates rebuild does over its pages.</summary>
public static class AttestationRecounts
{
    /// <summary>Recounts the claim in steps of at most <paramref name="limit"/>; false when other writes kept winning.</summary>
    public static async Task<bool> RecountAsync(
        this IAttestationStore store,
        QxId claimId,
        Func<QxId, QxId?, CancellationToken, Task<(bool Counted, long Generation)>> standing,
        CancellationToken cancellationToken,
        int limit = 50)
    {
        ArgumentNullException.ThrowIfNull(store);
        AttestationRecount? step;
        do
        {
            step = await store.RecountAsync(claimId, limit, standing, cancellationToken);
        }
        while (step is { Reports: null });

        return step is not null;
    }
}
