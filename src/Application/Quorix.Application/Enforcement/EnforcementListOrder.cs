// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Quorix.Application.Features.Jobs;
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
public sealed partial class EnforcementListOrder(IHashKeyStore keys, ILogger<EnforcementListOrder> logger)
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

    /// <summary>The place of the action decided at <paramref name="startsAt"/>.</summary>
    /// <exception cref="EnforcementListKeyDamagedException">The stored key cannot be read. It is not replaced: a new key would place listed actions a second time.</exception>
    public async Task<EnforcementListPlace> PlaceAsync(QxId actionId, DateTimeOffset startsAt, CancellationToken cancellationToken)
    {
        byte[] key = Volatile.Read(ref _key) ?? await LoadAsync(cancellationToken);
        byte[] id = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64BigEndian(id, actionId.Value);
        byte[] hash = HMACSHA256.HashData(key, id);

        ulong weekMilliseconds = (ulong)TimeSpan.FromDays(WeekDays).TotalMilliseconds;
        long offset = (long)(BinaryPrimitives.ReadUInt64BigEndian(hash) % weekMilliseconds);
        ushort low = BinaryPrimitives.ReadUInt16BigEndian(hash.AsSpan(sizeof(ulong)));
        QxId listingId = QxId.Create(WeekOf(startsAt).ToUnixTimeMilliseconds() + offset, low >> QxId.SequenceBits, low & QxId.MaxSequence);
        return new EnforcementListPlace(listingId, BinaryPrimitives.ReadUInt64BigEndian(hash.AsSpan(sizeof(ulong) + sizeof(ushort))));
    }

    private async Task<byte[]> LoadAsync(CancellationToken cancellationToken)
    {
        byte[] candidate = RandomNumberGenerator.GetBytes(IHashKeyStore.KeyLength);
        byte[] key;
        try
        {
            key = await keys.GetOrAddAsync(HashKeyPurpose.EnforcementListOrder, candidate, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            throw new EnforcementListKeyDamagedException(exception);
        }

        if (key.AsSpan().SequenceEqual(candidate))
        {
            LogKeyCreated(logger);
        }

        Volatile.Write(ref _key, key);
        return key;
    }

    [LoggerMessage(EventId = 3123, Level = LogLevel.Warning, Message = "Enforcement ledger: no order key was stored, so a new one was. Expected once, on first use. At any other time the old key was deleted: follow the lost-key steps in the safety and enforcement feature document.")]
    private static partial void LogKeyCreated(ILogger logger);
}

/// <summary>Where an action goes in the listing: <see cref="EnforcementListEntry.ListingId"/> and <see cref="EnforcementListEntry.Tiebreak"/>.</summary>
public readonly record struct EnforcementListPlace(QxId ListingId, ulong Tiebreak);
