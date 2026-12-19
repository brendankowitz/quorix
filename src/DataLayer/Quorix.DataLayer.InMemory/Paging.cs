// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Text;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory;

/// <summary>
/// Key-based paging: items are ordered by an ordinal key and the continuation token encodes the last key
/// returned, so a page boundary stays stable when items are added elsewhere in the list.
/// </summary>
internal static class Paging
{
    public static Page<T> Read<T>(IEnumerable<(string Key, T Item)> items, int limit, string? continuationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        string? after = Decode(continuationToken);
        List<(string Key, T Item)> ordered = [.. items
            .Where(i => after is null || string.CompareOrdinal(i.Key, after) > 0)
            .OrderBy(i => i.Key, StringComparer.Ordinal)
            .Take(limit + 1)];
        bool more = ordered.Count > limit;
        List<(string Key, T Item)> page = more ? ordered[..limit] : ordered;
        return new Page<T>([.. page.Select(i => i.Item)], more ? Encode(page[^1].Key) : null);
    }

    private static string Encode(string key) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(key));

    private static string? Decode(string? token)
    {
        if (token is null)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(Base64Url.DecodeFromChars(token));
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("The continuation token is not one this store returned; pass back the token from the previous page unchanged.", nameof(token), exception);
        }
    }
}
