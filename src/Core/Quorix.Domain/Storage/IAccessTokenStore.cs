// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// Issued access tokens, keyed by agent and token hash. Storage contract: one row per token in the
/// agent's partition. Nothing here updates a token; expired rows are removed by
/// <see cref="PurgeExpiredAsync"/>, which the issuer runs for the agent it is issuing to.
/// </summary>
public interface IAccessTokenStore
{
    /// <summary>Inserts a token if absent. A token hash is 256 random bits, so a collision is a fault.</summary>
    Task<WriteOutcome> AddAsync(AccessTokenRecord token, CancellationToken cancellationToken);

    /// <summary>The token with this hash issued to this agent, or null. Expired tokens may still be returned; callers check expiry.</summary>
    Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken);

    /// <summary>Deletes the agent's tokens that expired at or before <paramref name="now"/> and returns how many unexpired ones remain.</summary>
    Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken);
}
