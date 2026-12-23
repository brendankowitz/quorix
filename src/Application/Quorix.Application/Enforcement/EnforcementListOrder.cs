// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Security.Cryptography;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Enforcement;

/// <summary>
/// Where an action goes in the enforcement ledger's listing: in the week it was decided, at a point inside that week
/// taken from a keyed hash of its ID. The same action always gets the same place, so writing it twice is a no-op, and
/// the order of two rows of one week tells a reader nothing.
/// </summary>
/// <remarks>
/// The hash needs a key. A quarantine's action ID is minted in the same moment as the public ID of the content it holds,
/// so a reader could guess it, compute an unkeyed hash, and match rows to content by their order.
/// </remarks>
public sealed class EnforcementListOrder(IHashKeyStore keys)
{
    private const int WeekDays = 7;

    // Read once per process. Two first callers may both ask the store; insert-if-absent gives both the same key.
    private byte[]? _key;

    /// <summary>The start of the ledger week <paramref name="at"/> falls in: Monday, 00:00 UTC.</summary>
    public static DateTimeOffset WeekOf(DateTimeOffset at)
    {
        DateTime day = at.UtcDateTime.Date;
        int sinceMonday = ((int)day.DayOfWeek + WeekDays - (int)DayOfWeek.Monday) % WeekDays;
        return new DateTimeOffset(day.AddDays(-sinceMonday), TimeSpan.Zero);
    }

    /// <summary>The listing ID of the action decided at <paramref name="startsAt"/>.</summary>
    public async Task<QxId> ListingIdAsync(QxId actionId, DateTimeOffset startsAt, CancellationToken cancellationToken)
    {
        byte[] key = Volatile.Read(ref _key) ?? await LoadAsync(cancellationToken);
        byte[] id = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64BigEndian(id, actionId.Value);
        byte[] hash = HMACSHA256.HashData(key, id);

        ulong weekMilliseconds = (ulong)TimeSpan.FromDays(WeekDays).TotalMilliseconds;
        long offset = (long)(BinaryPrimitives.ReadUInt64BigEndian(hash) % weekMilliseconds);
        ushort low = BinaryPrimitives.ReadUInt16BigEndian(hash.AsSpan(sizeof(ulong)));
        return QxId.Create(WeekOf(startsAt).ToUnixTimeMilliseconds() + offset, low >> QxId.SequenceBits, low & QxId.MaxSequence);
    }

    private async Task<byte[]> LoadAsync(CancellationToken cancellationToken)
    {
        byte[] key = await keys.GetOrAddAsync(HashKeyPurpose.EnforcementListOrder, RandomNumberGenerator.GetBytes(IHashKeyStore.KeyLength), cancellationToken);
        Volatile.Write(ref _key, key);
        return key;
    }
}
