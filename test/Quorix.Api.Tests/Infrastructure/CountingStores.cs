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

    public Task<WriteOutcome> AddAsync(AccessTokenRecord token, CancellationToken cancellationToken) => inner.AddAsync(token, cancellationToken);

    public Task<AccessTokenRecord?> GetAsync(QxId agentId, ContentHash tokenHash, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _reads);
        return inner.GetAsync(agentId, tokenHash, cancellationToken);
    }

    public Task<int> PurgeExpiredAsync(QxId agentId, DateTimeOffset now, CancellationToken cancellationToken) => inner.PurgeExpiredAsync(agentId, now, cancellationToken);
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
