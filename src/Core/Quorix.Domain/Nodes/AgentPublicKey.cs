// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Security.Cryptography;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>An agent's Ed25519 public key. The server stores public keys only, never secrets.</summary>
/// <param name="Key">The raw public key.</param>
/// <param name="AddedAt">When it was added, for display.</param>
/// <param name="Incarnation">
/// Random, fresh each time the key is added. Access tokens record the incarnation of the key they were
/// issued for, so a key revoked and added again does not revive the tokens of its earlier life, however
/// close together the two happen. <see cref="Guid.Empty"/> only for keys stored before incarnations existed.
/// </param>
public sealed record AgentPublicKey(ImmutableArray<byte> Key, DateTimeOffset AddedAt, Guid Incarnation)
{
    /// <summary>A key being added now, with a fresh incarnation.</summary>
    public static AgentPublicKey Add(ImmutableArray<byte> key, DateTimeOffset now) => new(key, now, Guid.NewGuid());

    /// <summary>The thumbprint of raw key bytes, without making a key record.</summary>
    public static string ThumbprintOf(ImmutableArray<byte> key) => new AgentPublicKey(key, default, default).Thumbprint;

    /// <summary>Length of an Ed25519 public key in bytes.</summary>
    public const int Ed25519KeyLength = 32;

    /// <summary>The key bytes; never default.</summary>
    public ImmutableArray<byte> Key { get; init => field = value.IsDefault ? [] : value; } = Key.IsDefault ? [] : Key;

    /// <summary>Crockford base32 of the first 80 bits of SHA-256 over the key; the key's storage row key.</summary>
    public string Thumbprint => CrockfordBase32.Encode(SHA256.HashData(Key.AsSpan()).AsSpan(0, 10));

    /// <summary>True when the key has the Ed25519 length.</summary>
    public bool IsWellFormed => Key.Length == Ed25519KeyLength;
}
