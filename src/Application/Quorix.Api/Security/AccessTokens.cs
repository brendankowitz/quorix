// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>
/// Opaque bearer tokens: <c>qxat.{agent ID}.{43 base64url characters}</c>, 256 random bits. Only the
/// SHA-256 of the whole token is stored (with the agent, key thumbprint, scopes and expiry), so a stolen
/// table does not yield usable tokens. The agent ID in the token only picks the storage partition; the
/// hash is what authenticates. Lookups are cached briefly per replica; revocation is enforced by the
/// caller re-reading the agent on every request (the key must still be present and the agent not banned).
/// An agent may also revoke one of its own tokens (<see cref="RevokeAsync"/>, RFC 7009), which frees its place.
/// The revoking replica refuses the token at once and for good: a revocation generation, checked under the same
/// lock as every cache publication, keeps a lookup that read the token before the delete from caching it afterwards.
/// Other replicas may accept it until their own cache entry lapses: at most 30 s from the start of the store read
/// that filled it. A read that takes that long is not used at all; it is repeated, or the token refused.
/// </summary>
public sealed class AccessTokens(IAccessTokenStore store, TimeProvider timeProvider) : IDisposable
{
    public const string Prefix = "qxat.";

    /// <summary>Token lifetime.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    /// <summary>Unexpired tokens one agent may hold; issuing more waits for some to expire.</summary>
    public const int MaxActivePerAgent = 20;

    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    private static readonly object Unknown = new();

    private const int MaxReads = 3;

    // On the same clock as everything else here, so an entry lapses exactly when the window it was given ends.
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 100_000, Clock = new CacheClock(timeProvider) });

    // Publishing a lookup and revoking are serialized per replica. Each revocation bumps the generation of its
    // hash's stripe after the store delete; a lookup that saw the stripe move while it read the store does not
    // publish what it read, so a read from before the delete can never be cached after it. Fixed memory, unlike
    // per-token tombstones, which a full cache could refuse to hold.
    private readonly Lock _publish = new();
    private readonly long[] _revocations = new long[64];

    /// <summary>
    /// Mints and stores a token for <paramref name="audience"/>, the canonical resource identifier; null when
    /// the agent already holds <see cref="MaxActivePerAgent"/>.
    /// </summary>
    public async Task<(string Token, AccessTokenRecord Record)?> IssueAsync(QxId agentId, AgentPublicKey key, AccessScopes scopes, string audience, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        DateTimeOffset now = timeProvider.GetUtcNow();

        // Housekeeping only; the cap is enforced by the insert itself, atomically with the count.
        await store.PurgeExpiredAsync(agentId, now, cancellationToken);
        string token = Prefix + agentId + "." + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        AccessTokenRecord record = new(agentId, Hash(token), key.Thumbprint, key.Incarnation, scopes, now, now + Lifetime, audience);
        if (!await store.TryAddAsync(record, MaxActivePerAgent, now, cancellationToken))
        {
            return null;
        }

        // Known on this replica from the start, so it works here even while its network is distrusted.
        Remember(record.TokenHash, record, now + CacheFor);
        return (token, record);
    }

    /// <summary>
    /// The unexpired record of a well-formed token, or null. With <paramref name="readStore"/> false only
    /// this replica's cache is consulted: a token it has not seen recently is null without a storage read.
    /// </summary>
    public async Task<AccessTokenRecord?> FindAsync(string token, CancellationToken cancellationToken, bool readStore = true)
    {
        if (!TryParse(token, out QxId agentId))
        {
            return null;
        }

        ContentHash hash = Hash(token);
        AccessTokenRecord? record;
        if (_cache.TryGetValue(hash, out object? cached))
        {
            record = cached as AccessTokenRecord;
        }
        else if (!readStore)
        {
            return null;
        }
        else
        {
            record = await ReadAndPublishAsync(agentId, hash, cancellationToken);
        }

        return record is not null && record.AgentId == agentId && record.ExpiresAt > timeProvider.GetUtcNow() ? record : null;
    }

    private async Task<AccessTokenRecord?> ReadAndPublishAsync(QxId agentId, ContentHash hash, CancellationToken cancellationToken)
    {
        int stripe = Stripe(hash);
        for (int attempt = 1; ; attempt++)
        {
            long generation = Volatile.Read(ref _revocations[stripe]);

            // What a read finds is trusted for CacheFor from when the read began, not from when it ended: a slow read
            // may predate a revocation on another replica by up to its own length, so the window is counted from here.
            DateTimeOffset readStart = timeProvider.GetUtcNow();
            AccessTokenRecord? record = await store.GetAsync(agentId, hash, cancellationToken);
            DateTimeOffset now = timeProvider.GetUtcNow();
            TimeSpan left = CacheFor - (now - readStart);
            lock (_publish)
            {
                bool overlapped = _revocations[stripe] != generation;
                if (!overlapped && left > TimeSpan.Zero)
                {
                    // Unknown hashes are remembered too, so a forged token repeated in a flood costs one read.
                    // A token is stored before it is returned, so an unknown hash cannot become valid later.
                    DateTimeOffset windowEnds = readStart + CacheFor;
                    Remember(hash, record, record is null || windowEnds < record.ExpiresAt ? windowEnds : record.ExpiresAt);
                    return record;
                }

                if (record is null || attempt == MaxReads)
                {
                    // Not found, or no read was both revocation-stable and fresh: the token is refused and nothing is
                    // cached (the caller sees an unknown token, 401); the next lookup reads the store again.
                    return null;
                }
            }

            // A revocation on this stripe overlapped the read and may have been this token's (its delete is done, so
            // reading again sees it), or the read took the whole window and may predate a revocation elsewhere.
        }
    }

    /// <summary>
    /// Revokes <paramref name="token"/> if it is <paramref name="agentId"/>'s: deletes it and frees its place
    /// under <see cref="MaxActivePerAgent"/>. False for a malformed token, another agent's or an unknown one.
    /// This replica refuses it at once; another replica that began a store read of it in the last 30 seconds may
    /// still accept it until that read's cache entry lapses, 30 seconds after the read began.
    /// </summary>
    public async Task<bool> RevokeAsync(string token, QxId agentId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (!TryParse(token, out QxId owner) || owner != agentId)
        {
            return false;
        }

        ContentHash hash = Hash(token);
        try
        {
            return await store.TryRemoveAsync(agentId, hash, cancellationToken);
        }
        finally
        {
            // After the delete, or after a failure that may have deleted it all the same: any lookup still holding
            // a read from before sees the stripe move, and this replica refuses the token from now on.
            lock (_publish)
            {
                _revocations[Stripe(hash)]++;
                Remember(hash, null, timeProvider.GetUtcNow() + CacheFor);
            }
        }
    }

    public void Dispose() => _cache.Dispose();

    private void Remember(ContentHash hash, AccessTokenRecord? record, DateTimeOffset until)
    {
        if (until > timeProvider.GetUtcNow())
        {
            _cache.Set<object>(hash, (object?)record ?? Unknown, new MemoryCacheEntryOptions { AbsoluteExpiration = until, Size = 1 });
        }
    }

    public static ContentHash Hash(string token) => ContentHash.Of(Encoding.UTF8.GetBytes(token));

    private static bool TryParse(string token, out QxId agentId)
    {
        agentId = default;
        if (token.Length != Prefix.Length + 13 + 1 + 43 || !token.StartsWith(Prefix, StringComparison.Ordinal) || token[Prefix.Length + 13] != '.')
        {
            return false;
        }

        return QxId.TryParse(token.AsSpan(Prefix.Length, 13), out agentId) && Base64Url.IsValid(token.AsSpan(Prefix.Length + 14));
    }

    private int Stripe(ContentHash hash) => (int)((uint)hash.GetHashCode() % (uint)_revocations.Length);

    /// <summary>The cache's clock: the same TimeProvider, so expiry follows it (and a test's fake clock).</summary>
    private sealed class CacheClock(TimeProvider timeProvider) : ISystemClock
    {
        public DateTimeOffset UtcNow => timeProvider.GetUtcNow();
    }
}
