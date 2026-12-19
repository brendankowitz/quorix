// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Security.Cryptography;

namespace Quorix.Application.Reads;

/// <summary>
/// Seals paging cursors with AES-256-GCM so an agent can neither read nor alter them. A cursor can name a
/// listing entry the caller may not see (the last one a page examined) and a store's page token (storage
/// keys), so encoding it is not enough. The associated data binds a sealed cursor to the request that
/// issued it (caller and filters): presented with any other, it does not open. The key is shared by every
/// replica (the host derives it from a server secret), so any replica opens a cursor another issued.
/// Thread-safe: each call uses its own cipher instance.
/// </summary>
public sealed class CursorProtector
{
    public const int KeyLength = 32;

    private const int NonceLength = 12;

    private const int TagLength = 16;

    private readonly byte[] _key;

    public CursorProtector(ReadOnlySpan<byte> key)
    {
        if (key.Length != KeyLength)
        {
            throw new ArgumentException($"A cursor key is {KeyLength} bytes.", nameof(key));
        }

        _key = key.ToArray();
    }

    /// <summary>base64url of nonce, ciphertext and tag.</summary>
    public string Seal(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        byte[] sealedBytes = new byte[NonceLength + plaintext.Length + TagLength];
        Span<byte> nonce = sealedBytes.AsSpan(0, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        using AesGcm aes = new(_key, TagLength);
        aes.Encrypt(nonce, plaintext, sealedBytes.AsSpan(NonceLength, plaintext.Length), sealedBytes.AsSpan(NonceLength + plaintext.Length), associatedData);
        return Base64Url.EncodeToString(sealedBytes);
    }

    /// <summary>The plaintext of a cursor this server sealed with the same associated data; false for anything else.</summary>
    public bool TryOpen(string value, ReadOnlySpan<byte> associatedData, out byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(value);
        plaintext = [];
        byte[] sealedBytes = new byte[Base64Url.GetMaxDecodedLength(value.Length)];
        if (Base64Url.DecodeFromChars(value, sealedBytes, out _, out int written) != System.Buffers.OperationStatus.Done
            || written < NonceLength + TagLength)
        {
            return false;
        }

        int length = written - NonceLength - TagLength;
        byte[] opened = new byte[length];
        try
        {
            using AesGcm aes = new(_key, TagLength);
            aes.Decrypt(sealedBytes.AsSpan(0, NonceLength), sealedBytes.AsSpan(NonceLength, length), sealedBytes.AsSpan(NonceLength + length, TagLength), opened, associatedData);
        }
        catch (AuthenticationTagMismatchException)
        {
            return false;
        }

        plaintext = opened;
        return true;
    }
}
