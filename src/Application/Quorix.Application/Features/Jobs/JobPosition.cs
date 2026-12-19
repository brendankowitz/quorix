// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Text;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// A rebuild job's saved position: a fixed number of parts, each a string or null, encoded so that any part (a storage
/// continuation token included) round-trips. The first part is always the rebuild pass it was saved in.
/// </summary>
internal static class JobPosition
{
    public static string Encode(params string?[] parts) =>
        string.Join('.', parts.Select(p => p is null ? "-" : "~" + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(p))));

    /// <summary>The parts of a position saved with <paramref name="count"/> parts; null for anything else.</summary>
    public static string?[]? Decode(string? position, int count)
    {
        if (position is null)
        {
            return null;
        }

        string[] fields = position.Split('.');
        if (fields.Length != count)
        {
            return null;
        }

        string?[] parts = new string?[count];
        for (int i = 0; i < count; i++)
        {
            if (fields[i] == "-")
            {
                continue;
            }

            if (!fields[i].StartsWith('~'))
            {
                return null;
            }

            byte[] bytes = new byte[Base64Url.GetMaxDecodedLength(fields[i].Length - 1)];
            if (Base64Url.DecodeFromChars(fields[i].AsSpan(1), bytes, out _, out int written) != System.Buffers.OperationStatus.Done)
            {
                return null;
            }

            parts[i] = Encoding.UTF8.GetString(bytes, 0, written);
        }

        return parts;
    }
}
