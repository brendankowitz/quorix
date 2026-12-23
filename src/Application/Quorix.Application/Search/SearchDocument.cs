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
/// At most <see cref="MaxWords"/> distinct words. Common ones are left out, except a thesis's symbol that is one word,
/// because some symbols are common words (IT, ON). Later words are not findable, which bounds what one version adds to the index.
/// </param>
public sealed record SearchDocument(int Version, ImmutableArray<string> Words)
{
    /// <summary>The most words one version is found by.</summary>
    public const int MaxWords = 128;

    /// <summary>A thesis: its symbol, also without the zeros in front that its market fills up, summary and claim texts. Not the body or the evidence.</summary>
    public static SearchDocument Of(Thesis thesis)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return Create(thesis.Version, thesis.Instrument.Symbol, [.. VenueSymbols.Spellings(thesis.Instrument).Skip(1), thesis.Summary, .. thesis.Claims.Select(c => c.Text)]);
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
        new(version, [.. SymbolWords(symbol).Union(Uncommon(SearchWords.Of(texts)), StringComparer.Ordinal).Take(MaxWords)]);

    // Only a symbol of one word may be a common word: an author can name a symbol the catalog does not list, and one
    // made of many common words would otherwise put the thesis in the list of each.
    private static IEnumerable<string> SymbolWords(string? symbol) =>
        symbol is not null && SearchWords.IsOneWord(symbol) ? SearchWords.Of(symbol) : Uncommon(SearchWords.Of(symbol));

    private static IEnumerable<string> Uncommon(IEnumerable<string> words) => words.Where(w => !SearchWords.IsCommon(w));
}
