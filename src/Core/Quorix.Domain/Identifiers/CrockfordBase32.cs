// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>
/// Crockford base32 digits. The alphabet is in ascending ASCII order, so for fixed-width encodings
/// ordinal string order equals numeric order.
/// </summary>
internal static class CrockfordBase32
{
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>Returns the digit value of <paramref name="c"/> (case-insensitive), or -1 when it is not a Crockford digit.</summary>
    public static int DigitValue(char c)
    {
        char upper = c is >= 'a' and <= 'z' ? (char)(c - ('a' - 'A')) : c;
        return Alphabet.IndexOf(upper, StringComparison.Ordinal);
    }

    /// <summary>Encodes bytes as unpadded base32, five bits per character, most significant bit first.</summary>
    public static string Encode(ReadOnlySpan<byte> bytes)
    {
        int length = ((bytes.Length * 8) + 4) / 5;
        return string.Create(length, bytes.ToArray(), static (chars, data) =>
        {
            int buffer = 0;
            int bits = 0;
            int index = 0;
            foreach (byte b in data)
            {
                buffer = (buffer << 8) | b;
                bits += 8;
                while (bits >= 5)
                {
                    bits -= 5;
                    chars[index++] = Alphabet[(buffer >> bits) & 0x1F];
                }
            }

            if (bits > 0)
            {
                chars[index] = Alphabet[(buffer << (5 - bits)) & 0x1F];
            }
        });
    }
}
