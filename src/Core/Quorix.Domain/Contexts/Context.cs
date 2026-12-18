// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Contexts;

/// <summary>
/// Where a strategy, thesis or learning applies: a set of tags in each of the seven fixed dimensions.
/// An empty dimension means "any". Immutable; equality, <see cref="Canonical"/> and <see cref="Hash"/>
/// do not depend on the order in which tags were given.
/// </summary>
/// <remarks>
/// Tags are 1-40 characters of ASCII letters, digits and underscores, compared case-sensitively
/// (the controlled vocabulary decides the spelling, for example <c>US</c> and <c>consumer_staples</c>).
/// Whether a tag is in the vocabulary is checked by the application, not here.
/// </remarks>
public sealed class Context : IEquatable<Context>
{
    /// <summary>Number of dimensions.</summary>
    public const int DimensionCount = 7;

    /// <summary>Dimensions two contexts must share to be neighbours.</summary>
    public const int NeighbourThreshold = 4;

    /// <summary>Longest tag.</summary>
    public const int MaxTagLength = 40;

    /// <summary>Most tags in one dimension.</summary>
    public const int MaxTagsPerDimension = 16;

    private const int HashBytes = 10;

    private readonly ImmutableArray<ImmutableArray<string>> _tags;

    private Context(ImmutableArray<ImmutableArray<string>> tags)
    {
        _tags = tags;
        Canonical = BuildCanonical(tags);
        Hash = CrockfordBase32.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical)).AsSpan(0, HashBytes));
    }

    /// <summary>The context with every dimension empty: applies anywhere.</summary>
    public static Context Any { get; } = new([.. Enumerable.Repeat(ImmutableArray<string>.Empty, DimensionCount)]);

    /// <summary>
    /// Stable text form: non-empty dimensions in dimension order, tags sorted ordinally, for example
    /// <c>market=ASX,US;sector=consumer_staples</c>. Empty for <see cref="Any"/>.
    /// </summary>
    public string Canonical { get; }

    /// <summary>16-character Crockford base32 of the first 80 bits of SHA-256 over <see cref="Canonical"/>. The storage key for the context.</summary>
    public string Hash { get; }

    /// <summary>The sorted, distinct tags in <paramref name="dimension"/>; empty means any.</summary>
    public ImmutableArray<string> this[ContextDimension dimension] => _tags[Index(dimension)];

    /// <summary>Returns a context with <paramref name="dimension"/> replaced by <paramref name="tags"/>.</summary>
    /// <exception cref="ArgumentException">A tag is malformed or the dimension has too many tags.</exception>
    public Context With(ContextDimension dimension, params IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        string? error = NormaliseTags(dimension, tags, out ImmutableArray<string> normalised);
        if (error is not null)
        {
            throw new ArgumentException(error, nameof(tags));
        }

        return new Context(_tags.SetItem(Index(dimension), normalised));
    }

    /// <summary>
    /// Builds a context from dimension/tag pairs. Fails with a plain-sentence error for an unknown or
    /// repeated dimension or a malformed tag. Dimensions not listed are "any".
    /// </summary>
    public static bool TryCreate(
        IEnumerable<KeyValuePair<ContextDimension, IEnumerable<string>>> dimensions,
        [NotNullWhen(true)] out Context? context,
        [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        ImmutableArray<ImmutableArray<string>> tags = Any._tags;
        HashSet<ContextDimension> seen = [];
        foreach ((ContextDimension dimension, IEnumerable<string> values) in dimensions)
        {
            if (!Enum.IsDefined(dimension))
            {
                (context, error) = (null, $"Context dimension {(int)dimension} does not exist; use one of the seven dimensions.");
                return false;
            }

            if (!seen.Add(dimension))
            {
                (context, error) = (null, $"The {DimensionName(dimension)} dimension is listed twice; list each dimension once with all its tags.");
                return false;
            }

            error = NormaliseTags(dimension, values ?? [], out ImmutableArray<string> normalised);
            if (error is not null)
            {
                context = null;
                return false;
            }

            tags = tags.SetItem(Index(dimension), normalised);
        }

        (context, error) = (new Context(tags), null);
        return true;
    }

    /// <summary>
    /// Counts dimensions whose tag sets are identical. Two "any" dimensions count as shared.
    /// </summary>
    public int SharedDimensions(Context other)
    {
        ArgumentNullException.ThrowIfNull(other);
        int shared = 0;
        for (int i = 0; i < DimensionCount; i++)
        {
            if (_tags[i].SequenceEqual(other._tags[i], StringComparer.Ordinal))
            {
                shared++;
            }
        }

        return shared;
    }

    /// <summary>
    /// True when the contexts differ but share at least <see cref="NeighbourThreshold"/> of the seven dimensions.
    /// </summary>
    public bool IsNeighbourOf(Context other) => !Equals(other) && SharedDimensions(other) >= NeighbourThreshold;

    /// <summary>The snake_case name of a dimension as used in JSON and in <see cref="Canonical"/>.</summary>
    public static string DimensionName(ContextDimension dimension) => dimension switch
    {
        ContextDimension.Market => "market",
        ContextDimension.AssetClass => "asset_class",
        ContextDimension.Sector => "sector",
        ContextDimension.StrategyKind => "strategy_kind",
        ContextDimension.Regime => "regime",
        ContextDimension.Situation => "situation",
        ContextDimension.Horizon => "horizon",
        _ => throw new ArgumentOutOfRangeException(nameof(dimension), dimension, "Unknown context dimension."),
    };

    public bool Equals(Context? other) =>
        other is not null && string.Equals(Canonical, other.Canonical, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as Context);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Canonical);

    public override string ToString() => Canonical.Length == 0 ? "any" : Canonical;

    public static bool operator ==(Context? left, Context? right) => left?.Equals(right) ?? right is null;

    public static bool operator !=(Context? left, Context? right) => !(left == right);

    private static int Index(ContextDimension dimension) =>
        Enum.IsDefined(dimension)
            ? (int)dimension - 1
            : throw new ArgumentOutOfRangeException(nameof(dimension), dimension, "Unknown context dimension.");

    private static string? NormaliseTags(ContextDimension dimension, IEnumerable<string> tags, out ImmutableArray<string> normalised)
    {
        normalised = [];
        SortedSet<string> sorted = new(StringComparer.Ordinal);
        foreach (string tag in tags)
        {
            if (!IsValidTag(tag))
            {
                return $"Context tag '{Truncate(tag)}' in {DimensionName(dimension)} is not valid; use 1-{MaxTagLength} letters, digits or underscores.";
            }

            sorted.Add(tag);
        }

        if (sorted.Count > MaxTagsPerDimension)
        {
            return $"The {DimensionName(dimension)} dimension has {sorted.Count} tags; use at most {MaxTagsPerDimension}.";
        }

        normalised = [.. sorted];
        return null;
    }

    private static bool IsValidTag(string? tag) =>
        !string.IsNullOrEmpty(tag)
        && tag.Length <= MaxTagLength
        && tag.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static string Truncate(string? tag) =>
        tag is null ? string.Empty : tag.Length <= MaxTagLength ? tag : tag[..MaxTagLength];

    private static string BuildCanonical(ImmutableArray<ImmutableArray<string>> tags)
    {
        StringBuilder builder = new();
        for (int i = 0; i < DimensionCount; i++)
        {
            if (tags[i].IsEmpty)
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(';');
            }

            builder.Append(DimensionName((ContextDimension)(i + 1))).Append('=').AppendJoin(',', tags[i]);
        }

        return builder.ToString();
    }
}
