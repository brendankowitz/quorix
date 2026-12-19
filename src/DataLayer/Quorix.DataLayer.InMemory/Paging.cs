// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.InMemory;

/// <summary>
/// Key-based paging: items are ordered by an ordinal key and the continuation token encodes the last key
/// returned, so a page boundary stays stable when items are added elsewhere in the list.
/// </summary>
/// <remarks>
/// A token is bound to the list it came from: it carries a tag of <c>scope</c> (the store, method and query
/// arguments), and a token from another list is rejected with <see cref="ArgumentException"/>, as the Azure
/// adapter does, instead of silently skipping to the same key in a different list.
/// </remarks>
internal static class Paging
{
    private const int ScopeTagLength = 12;

    public static Page<T> Read<T>(string scope, IEnumerable<(string Key, T Item)> items, int limit, string? continuationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        byte[] tag = Tag(scope);
        string? after = Decode(continuationToken, tag);
        List<(string Key, T Item)> ordered = [.. items
            .Where(i => after is null || string.CompareOrdinal(i.Key, after) > 0)
            .OrderBy(i => i.Key, StringComparer.Ordinal)
            .Take(limit + 1)];
        bool more = ordered.Count > limit;
        List<(string Key, T Item)> page = more ? ordered[..limit] : ordered;
        return new Page<T>([.. page.Select(i => i.Item)], more ? Encode(page[^1].Key, tag) : null);
    }

    private static byte[] Tag(string scope) => SHA256.HashData(Encoding.UTF8.GetBytes(scope))[..ScopeTagLength];

    private static string Encode(string key, byte[] tag) => Base64Url.EncodeToString([.. tag, .. Encoding.UTF8.GetBytes(key)]);

    private static string? Decode(string? token, byte[] tag)
    {
        if (token is null)
        {
            return null;
        }

        if (Base64Url.IsValid(token)
            && Base64Url.DecodeFromChars(token) is { Length: > ScopeTagLength } decoded
            && decoded.AsSpan(0, ScopeTagLength).SequenceEqual(tag))
        {
            return Encoding.UTF8.GetString(decoded.AsSpan(ScopeTagLength));
        }

        throw new ArgumentException("The continuation token is not one this list returned; pass back the token from the previous page of the same list unchanged.", nameof(token));
    }
}
