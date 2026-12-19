// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using NSec.Cryptography;

namespace Quorix.Api.Security;

/// <summary>Ed25519 verification (RFC 8032) through NSec/libsodium; the BCL has no Ed25519.</summary>
public static class Ed25519
{
    public const int SignatureLength = 64;

    /// <summary>True when <paramref name="signature"/> is a valid signature of <paramref name="data"/> under the raw 32-byte <paramref name="publicKey"/>.</summary>
    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        SignatureAlgorithm algorithm = SignatureAlgorithm.Ed25519;
        return signature.Length == SignatureLength
            && PublicKey.TryImport(algorithm, publicKey, KeyBlobFormat.RawPublicKey, out PublicKey? key)
            && algorithm.Verify(key!, data, signature);
    }
}
