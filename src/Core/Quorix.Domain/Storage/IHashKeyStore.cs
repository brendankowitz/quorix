// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// Random keys for keyed hashes that every replica and every deployment must agree on, one per
/// <see cref="HashKeyPurpose"/>. A key is stored once, insert-if-absent, and from then on every caller gets that key:
/// the application never changes or deletes one. Keys are secrets: never log or return them. Storage contract: one row
/// per purpose, in a table of its own so that access to other tables (the feedback sync reads <c>Feedback</c>) never
/// includes the keys.
/// </summary>
public interface IHashKeyStore
{
    /// <summary>The length of every key, in bytes.</summary>
    const int KeyLength = 32;

    /// <summary>
    /// The key stored for <paramref name="purpose"/>, storing <paramref name="candidate"/> first when there is none.
    /// Of concurrent callers, on any replica, every one gets the key that was stored first. The returned array is the
    /// caller's own copy.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="candidate"/> is not <see cref="KeyLength"/> bytes.</exception>
    /// <exception cref="InvalidDataException">The stored key is not <see cref="KeyLength"/> bytes.</exception>
    Task<byte[]> GetOrAddAsync(HashKeyPurpose purpose, ReadOnlyMemory<byte> candidate, CancellationToken cancellationToken);
}
