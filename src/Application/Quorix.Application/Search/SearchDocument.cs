// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Search;

/// <summary>
/// The searchable words of one version of an item. The index is written from this and a search checks the current
/// version against it, so the two never disagree about what is searchable.
/// </summary>
/// <param name="Version">The version read; 1 for a learning, which never changes.</param>
/// <param name="Words">
/// At most <see cref="MaxWords"/> distinct words. Common ones are left out, except those of a thesis's symbol, because
/// some symbols are common words (IT, ON). Later words are not findable, which bounds what one version adds to the index.
/// </param>
public sealed record SearchDocument(int Version, ImmutableArray<string> Words)
{
    /// <summary>The most words one version is found by.</summary>
    public const int MaxWords = 128;

    /// <summary>A thesis: its symbol, summary and claim texts. Not the body or the evidence.</summary>
    public static SearchDocument Of(Thesis thesis)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return Create(thesis.Version, thesis.Instrument.Symbol, [thesis.Summary, .. thesis.Claims.Select(c => c.Text)]);
    }

    /// <summary>A strategy: its name, kind and summary. Not the JSON spec.</summary>
    public static SearchDocument Of(Strategy strategy)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        return Create(strategy.Version, null, [strategy.Name, strategy.Kind, strategy.Summary]);
    }

    /// <summary>A learning: the statement of when it applies.</summary>
    public static SearchDocument Of(Learning learning)
    {
        ArgumentNullException.ThrowIfNull(learning);
        return Create(1, null, [learning.Condition]);
    }

    private static SearchDocument Create(int version, string? symbol, IEnumerable<string?> texts) =>
        new(version, [.. SearchWords.Of(symbol).Union(SearchWords.Of(texts).Where(w => !SearchWords.IsCommon(w)), StringComparer.Ordinal).Take(MaxWords)]);
}
