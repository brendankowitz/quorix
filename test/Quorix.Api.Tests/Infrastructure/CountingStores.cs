// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>An access-token store that counts its reads, over a real InMemory store.</summary>
public sealed class CountingAccessTokenStore(IAccessTokenStore inner) : IAccessTokenStore
{
    private int _reads;

    public int Reads => Volatile.Read(ref _reads);

    public Task<bool> TryAddAsync(AccessTokenRecord token, int maxLive, DateTimeOffset now, CancellationToken cancellationToken) => inner.TryAddAsync(token, maxLive, now, cancellationToken);

    public Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _reads);
        return inner.GetAsync(agentId, tokenHash, cancellationToken);
    }

    public Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken) => inner.PurgeExpiredAsync(agentId, now, cancellationToken);

    public Task<bool> TryRemoveAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken) => inner.TryRemoveAsync(agentId, tokenHash, cancellationToken);
}

/// <summary>A use-once store that counts purges asked for by the request-signature check, over a real InMemory store.</summary>
public sealed class CountingUseOnceStore(IUseOnceStore inner) : IUseOnceStore
{
    private int _signaturePurges;

    public int SignaturePurges => Volatile.Read(ref _signaturePurges);

    public Task<bool> TryUseAsync(UseOnceKey key, DateTimeOffset expiresAt, CancellationToken cancellationToken) => inner.TryUseAsync(key, expiresAt, cancellationToken);

    public Task<int> PurgeExpiredAsync(UseOnceKey near, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (near.Kind == UseOnceKind.RequestSignature)
        {
            Interlocked.Increment(ref _signaturePurges);
        }

        return inner.PurgeExpiredAsync(near, now, cancellationToken);
    }
}

/// <summary>An instance-slot store that records every expiry it is asked to set, over a real InMemory store.</summary>
public sealed class RecordingInstanceSlotStore(IInstanceSlotStore inner) : IInstanceSlotStore
{
    private readonly Lock _gate = new();
    private readonly List<DateTimeOffset> _renewals = [];

    /// <summary>The expiries of every renewal and release, in order.</summary>
    public IReadOnlyList<DateTimeOffset> Renewals
    {
        get
        {
            lock (_gate)
            {
                return [.. _renewals];
            }
        }
    }

    public Task<Versioned<InstanceSlotLease>?> TryClaimAsync(InstanceSlotLease lease, DateTimeOffset now, CancellationToken cancellationToken) => inner.TryClaimAsync(lease, now, cancellationToken);

    public Task<Versioned<InstanceSlotLease>?> TryRenewAsync(InstanceSlotLease lease, VersionToken expected, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _renewals.Add(lease.ExpiresAt);
        }

        return inner.TryRenewAsync(lease, expected, cancellationToken);
    }
}
