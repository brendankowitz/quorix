// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text;
using Quorix.Domain.Storage;

namespace Quorix.Api.Abuse;

/// <summary>
/// The keyed hash a feedback report records instead of the client's address: HMAC-SHA256 of the client network (its
/// IPv4 address or IPv6 /64, <see cref="ClientNetwork"/>), truncated to 128 bits. The key is a random one stored once in
/// storage (<see cref="IHashKeyStore"/>, <see cref="HashKeyPurpose.FeedbackNetwork"/>), so every replica, restart and
/// deployment computes the same hash and the per-network feedback limits, which count stored reports by it, hold across
/// them. Without the key, which lives in a table of its own, a hash cannot be reversed by trying addresses.
/// </summary>
public sealed class FeedbackNetworks(IHashKeyStore keys)
{
    // Read once per process. Two first callers may both ask the store; insert-if-absent gives both the same key.
    private byte[]? _key;

    /// <summary>The hash of the caller's network.</summary>
    public async Task<string> HashOfAsync(HttpContext context, CancellationToken cancellationToken)
    {
        byte[] key = Volatile.Read(ref _key) ?? await LoadAsync(cancellationToken);
        return HashOf(key, ClientNetwork.Key(context));
    }

    private async Task<byte[]> LoadAsync(CancellationToken cancellationToken)
    {
        byte[] key = await keys.GetOrAddAsync(HashKeyPurpose.FeedbackNetwork, RandomNumberGenerator.GetBytes(IHashKeyStore.KeyLength), cancellationToken);
        Volatile.Write(ref _key, key);
        return key;
    }

    private static string HashOf(byte[] key, string network) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(network)), 0, FeedbackSubmitter.NetworkHashLength / 2);
}
