// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;

namespace Quorix.Application.Views;

/// <summary>Readable labels for contexts and their grid axes.</summary>
public static class ContextLabels
{
    /// <summary>A context's tags across dimensions, for example <c>US · consumer staples</c>; <c>any context</c> when it has none.</summary>
    public static string Describe(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string[] parts =
        [
            .. Enum.GetValues<ContextDimension>()
                .Select(d => context[d])
                .Where(tags => !tags.IsEmpty)
                .Select(tags => string.Join(", ", tags.Select(Tag))),
        ];
        return parts.Length == 0 ? "any context" : string.Join(" · ", parts);
    }

    /// <summary>The grid key for a dimension: its tags joined with <c>+</c>, or <c>any</c>.</summary>
    public static string Key(Context context, ContextDimension dimension)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context[dimension].IsEmpty ? "any" : string.Join("+", context[dimension]);
    }

    /// <summary>The label for a grid key.</summary>
    public static string Label(string key) => key == "any" ? "Any" : string.Join(" + ", key.Split('+').Select(Tag));

    /// <summary>A tag as words: <c>consumer_staples</c> is <c>consumer staples</c>; short market codes are upper case.</summary>
    public static string Tag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return tag.Length <= 3 ? tag.ToUpperInvariant() : tag.Replace('_', ' ');
    }
}
