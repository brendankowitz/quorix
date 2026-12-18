// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace Quorix.Domain.Identifiers;

/// <summary>
/// SHA-256 of an object's canonical JSON, written as 64 lower-case hex characters. Fixed before the
/// first write, so a replayed write can be recognised as the same content.
/// </summary>
public readonly record struct ContentHash
{
    private const int HexLength = 64;

    private ContentHash(string value) => Value = value;

    /// <summary>The 64-character lower-case hex digest.</summary>
    public string Value { get; }

    /// <summary>Hashes canonical UTF-8 bytes.</summary>
    public static ContentHash Of(ReadOnlySpan<byte> canonicalUtf8) =>
        new(Convert.ToHexStringLower(SHA256.HashData(canonicalUtf8)));

    /// <summary>Parses a 64-character hex digest (either case); returns false for anything else.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out ContentHash result)
    {
        result = default;
        if (s is null || s.Length != HexLength || !s.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        result = new ContentHash(s.ToLowerInvariant());
        return true;
    }

    public override string ToString() => Value;
}
