// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>Key-ordered paging for the fakes: the token is the last key returned.</summary>
internal static class FakePaging
{
    public static Page<T> Read<T>(IEnumerable<(string Key, T Item)> items, int limit, string? continuationToken)
    {
        (string Key, T Item)[] ordered = [.. items
            .Where(i => continuationToken is null || string.CompareOrdinal(i.Key, continuationToken) > 0)
            .OrderBy(i => i.Key, StringComparer.Ordinal)];
        bool more = ordered.Length > limit;
        (string Key, T Item)[] page = more ? ordered[..limit] : ordered;
        return new Page<T>([.. page.Select(i => i.Item)], more ? page[^1].Key : null);
    }
}
