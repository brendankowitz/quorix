// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.Testing;

/// <summary>Helpers the suites share: deep equality through JSON, and reading every page of a list.</summary>
public static class Equivalence
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    /// <summary>
    /// Asserts that two objects hold the same data. Generated record equality compares arrays by
    /// reference, so a stored-and-read record is compared through its JSON form instead.
    /// </summary>
    public static void ShouldBeEquivalentJson<T>(this T actual, T expected) =>
        JsonSerializer.Serialize(actual, Options).ShouldBe(JsonSerializer.Serialize(expected, Options));

    /// <summary>Reads every page, following continuation tokens, and returns the items in order.</summary>
    public static async Task<List<T>> ReadAllAsync<T>(Func<string?, Task<Page<T>>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        List<T> items = [];
        string? token = null;
        for (int pages = 0; pages < 1_000; pages++)
        {
            Page<T> page = await read(token);
            items.AddRange(page.Items);
            token = page.ContinuationToken;
            if (token is null)
            {
                return items;
            }
        }

        throw new InvalidOperationException("The list did not end after 1,000 pages.");
    }
}
