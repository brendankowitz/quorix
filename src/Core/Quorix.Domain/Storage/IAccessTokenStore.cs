// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// Issued access tokens, keyed by agent and token hash. Storage contract: one row per token in the
/// agent's partition, plus one ledger row listing the expiry of each token it holds, which every insert
/// updates in the same entity-group transaction under If-Match. Nothing here updates a token; expired
/// rows are removed by <see cref="PurgeExpiredAsync"/>, which the issuer runs for the agent it is issuing to,
/// and a revoked one by <see cref="TryRemoveAsync"/>, which updates the ledger in the same transaction.
/// </summary>
public interface IAccessTokenStore
{
    /// <summary>
    /// Inserts a token if the agent holds fewer than <paramref name="maxLive"/> tokens unexpired at
    /// <paramref name="now"/>; the count and the insert are one atomic step, so concurrent issuers never
    /// exceed the limit. False when the limit is reached. A token hash is 256 random bits, so a hash
    /// already stored is a fault: <see cref="InvalidOperationException"/>.
    /// </summary>
    Task<bool> TryAddAsync(AccessTokenRecord token, int maxLive, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>The token with this hash issued to this agent, or null. Expired tokens may still be returned; callers check expiry.</summary>
    Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken);

    /// <summary>Deletes the agent's tokens that expired at or before <paramref name="now"/> and returns how many unexpired ones remain.</summary>
    Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the agent's token with this hash and frees its place in the count <see cref="TryAddAsync"/>
    /// checks, as one atomic step. False when the agent holds no token with this hash. Revocation.
    /// </summary>
    Task<bool> TryRemoveAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken);
}
