// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;

namespace Quorix.Application.Reads;

/// <summary>
/// Seals paging cursors with AES-256-GCM so an agent can neither read nor alter them. A cursor can name a
/// listing entry the caller may not see (the last one a page examined) and a store's page token (storage
/// keys), so encoding it is not enough. The associated data binds a sealed cursor to the request that
/// issued it (caller and filters): presented with any other, it does not open. The keys are shared by every
/// replica (the host derives them from a server secret), so any replica opens a cursor another issued.
/// Sealing is randomized (a fresh nonce each time), so the same position seals differently on every request;
/// <see cref="Validator"/> is the deterministic counterpart, an HMAC of the same position under a key of its
/// own, for conditional requests. Thread-safe: each call uses its own cipher instance.
/// </summary>
public sealed class CursorProtector
{
    public const int KeyLength = 32;

    /// <summary>The first byte of every sealed cursor: the format, checked before the seal.</summary>
    public const byte FormatVersion = 1;

    private const int NonceLength = 12;

    private const int TagLength = 16;

    private const int ValidatorLength = 16;

    private readonly byte[] _sealKey;

    private readonly byte[] _validatorKey;

    /// <param name="sealKey">The AES-256-GCM key that seals cursors.</param>
    /// <param name="validatorKey">The HMAC-SHA256 key of <see cref="Validator"/>; never the seal key.</param>
    public CursorProtector(ReadOnlySpan<byte> sealKey, ReadOnlySpan<byte> validatorKey)
    {
        if (sealKey.Length != KeyLength || validatorKey.Length != KeyLength)
        {
            throw new ArgumentException($"Cursor keys are {KeyLength} bytes each.", nameof(sealKey));
        }

        if (sealKey.SequenceEqual(validatorKey))
        {
            throw new ArgumentException("The validator key must differ from the seal key.", nameof(validatorKey));
        }

        _sealKey = sealKey.ToArray();
        _validatorKey = validatorKey.ToArray();
    }

    /// <summary>base64url of the format version, nonce, ciphertext and tag.</summary>
    public string Seal(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        byte[] sealedBytes = new byte[1 + NonceLength + plaintext.Length + TagLength];
        sealedBytes[0] = FormatVersion;
        Span<byte> nonce = sealedBytes.AsSpan(1, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        using AesGcm aes = new(_sealKey, TagLength);
        aes.Encrypt(nonce, plaintext, sealedBytes.AsSpan(1 + NonceLength, plaintext.Length), sealedBytes.AsSpan(1 + NonceLength + plaintext.Length), associatedData);
        return Base64Url.EncodeToString(sealedBytes);
    }

    /// <summary>
    /// Opens a cursor: <see cref="CursorOpening.Malformed"/> when it is not a sealed cursor of this format at
    /// all (not base64url, too short, another format version), <see cref="CursorOpening.NotAuthentic"/> when it
    /// has the form but does not open under this key and associated data (sealed under a key since rotated, for
    /// another caller or search, or altered), and <see cref="CursorOpening.Opened"/> with its plaintext.
    /// </summary>
    public CursorOpening TryOpen(string value, ReadOnlySpan<byte> associatedData, out byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(value);
        plaintext = [];
        byte[] sealedBytes = new byte[Base64Url.GetMaxDecodedLength(value.Length)];
        if (Base64Url.DecodeFromChars(value, sealedBytes, out _, out int written) != System.Buffers.OperationStatus.Done
            || written < 1 + NonceLength + TagLength
            || sealedBytes[0] != FormatVersion)
        {
            return CursorOpening.Malformed;
        }

        int length = written - 1 - NonceLength - TagLength;
        byte[] opened = new byte[length];
        try
        {
            using AesGcm aes = new(_sealKey, TagLength);
            aes.Decrypt(sealedBytes.AsSpan(1, NonceLength), sealedBytes.AsSpan(1 + NonceLength, length), sealedBytes.AsSpan(1 + NonceLength + length, TagLength), opened, associatedData);
        }
        catch (AuthenticationTagMismatchException)
        {
            return CursorOpening.NotAuthentic;
        }

        plaintext = opened;
        return CursorOpening.Opened;
    }

    /// <summary>
    /// A deterministic, keyed stand-in for the cursor that <see cref="Seal"/> makes of the same plaintext and
    /// associated data: equal positions give equal validators, and without the key it says nothing about the
    /// position. base64url of a truncated HMAC-SHA256 over the length-prefixed associated data and plaintext.
    /// </summary>
    public string Validator(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        byte[] input = new byte[4 + associatedData.Length + plaintext.Length];
        BinaryPrimitives.WriteInt32BigEndian(input, associatedData.Length);
        associatedData.CopyTo(input.AsSpan(4));
        plaintext.CopyTo(input.AsSpan(4 + associatedData.Length));
        return Base64Url.EncodeToString(HMACSHA256.HashData(_validatorKey, input).AsSpan(0, ValidatorLength));
    }
}

/// <summary>What <see cref="CursorProtector.TryOpen"/> made of a cursor.</summary>
public enum CursorOpening
{
    /// <summary>Opened: the plaintext is the one sealed.</summary>
    Opened = 1,

    /// <summary>Not a sealed cursor of this format.</summary>
    Malformed = 2,

    /// <summary>Has the form, but does not open under this key and associated data.</summary>
    NotAuthentic = 3,
}
