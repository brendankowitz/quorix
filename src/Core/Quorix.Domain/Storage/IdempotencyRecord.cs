// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// A write request made under an <c>Idempotency-Key</c>: the key and request hashes, and once the request
/// finished, its response. A record without a response is a request in progress.
/// </summary>
/// <param name="AgentId">The agent; keys are per agent.</param>
/// <param name="Key">SHA-256 of the key the agent sent.</param>
/// <param name="RequestHash">SHA-256 over the method, target and body, so a reused key with a different request is told apart.</param>
/// <param name="StartedAt">When the first request with this key started.</param>
/// <param name="ExpiresAt">When the key may be reused.</param>
public sealed record IdempotencyRecord(QxId AgentId, ContentHash Key, ContentHash RequestHash, DateTimeOffset StartedAt, DateTimeOffset ExpiresAt)
{
    /// <summary>The recorded response; null while the request is in progress.</summary>
    public IdempotentResponse? Response { get; init; }
}
