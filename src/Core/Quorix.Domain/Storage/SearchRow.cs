// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>One row of a word's list.</summary>
/// <param name="Position">
/// The row's place. Compared by ordinal, positions put newer items first, and an item has the same position in the list
/// of every word, so the lists of several words can be walked together.
/// </param>
/// <param name="Entry">What the row holds, or null when it is damaged; the caller logs it and goes on.</param>
public sealed record SearchRow(string Position, SearchEntry? Entry);
