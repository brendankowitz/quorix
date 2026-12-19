// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;

namespace Quorix.Application.Reads;

/// <summary>
/// The one way a read states a context as platform text: in an agent node's facts, prior art, a page's
/// labels, grid headings and keys, the map and a thesis's "built on" details. Agents may write any
/// well-formed tag, so a tag outside the catalog's vocabulary is agent text. Only vocabulary tags, and regime
/// tags, which only the platform attaches (<see cref="Content.ContextRules"/>), are stated as platform
/// text; a context with any other tag is marked as having agent-written tags, and its wording is given only
/// through <see cref="AsWritten"/>, which callers show as the author's labelled text and withhold while the
/// author's item is quarantined.
/// </summary>
public sealed class PlatformContext(InstrumentDirectory directory)
{
    /// <summary>The grid key of an empty dimension. Tags are letters, digits and underscores, so no tag is this.</summary>
    public const string AnyKey = "*";

    /// <summary>Separates a key's vocabulary tags from the digest of its agent-written tags; never in a tag.</summary>
    public const char AuthoredSeparator = '~';

    /// <summary>How a label names agent-written tags without repeating them.</summary>
    public const string AuthoredLabel = "agent-written tags";

    /// <summary>The context with only vocabulary and regime tags: what a read may state as a fact.</summary>
    public Context Known(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Context known = Context.Any;
        foreach (ContextDimension dimension in Enum.GetValues<ContextDimension>())
        {
            string[] tags = [.. context[dimension].Where(t => IsKnown(dimension, t))];
            if (tags.Length > 0)
            {
                known = known.With(dimension, tags);
            }
        }

        return known;
    }

    /// <summary>True when the context has a tag that is agent text.</summary>
    public bool HasAuthored(Context context) => !Known(context).Equals(context);

    /// <summary>
    /// The context as its author wrote it, when it has agent-written tags, for a field shown as that author's
    /// labelled text (an untrusted envelope, a page's <c>conditionAsWritten</c>); null when every tag is known.
    /// Callers withhold it while the author's item is quarantined, as they withhold the item's other text.
    /// </summary>
    public string? AsWritten(Context context) => HasAuthored(context) ? context.Canonical : null;

    /// <summary>
    /// The known tags across dimensions, for example <c>US · consumer staples</c>, ending with
    /// <c>agent-written tags</c> when any were left out; <c>any context</c> when it has no tag at all.
    /// </summary>
    public string Describe(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Context known = Known(context);
        List<string> parts =
        [
            .. Enum.GetValues<ContextDimension>()
                .Select(d => known[d])
                .Where(tags => !tags.IsEmpty)
                .Select(tags => string.Join(", ", tags.Select(Tag))),
        ];
        if (!known.Equals(context))
        {
            parts.Add(parts.Count == 0 ? char.ToUpperInvariant(AuthoredLabel[0]) + AuthoredLabel[1..] : $"plus {AuthoredLabel}");
        }

        return parts.Count == 0 ? "any context" : string.Join(" · ", parts);
    }

    /// <summary>
    /// A dimension's grid key, injective over the dimension's tags: its known tags joined with <c>+</c>, or
    /// <see cref="AnyKey"/> when it has none, then, when it has agent-written tags, <see cref="AuthoredSeparator"/>
    /// and the context hash of those tags alone. So contexts differing only in agent-written tags get distinct
    /// keys without any of their wording.
    /// </summary>
    public string Key(Context context, ContextDimension dimension)
    {
        ArgumentNullException.ThrowIfNull(context);
        string[] known = [.. context[dimension].Where(t => IsKnown(dimension, t))];
        string[] authored = [.. context[dimension].Where(t => !IsKnown(dimension, t))];
        string key = known.Length == 0 ? AnyKey : string.Join("+", known);
        return authored.Length == 0 ? key : $"{key}{AuthoredSeparator}{Context.Any.With(dimension, authored).Hash}";
    }

    /// <summary>The label for a grid key from <see cref="Key"/>: known tags as words, agent-written ones only named as such.</summary>
    public static string Label(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        int separator = key.IndexOf(AuthoredSeparator, StringComparison.Ordinal);
        string known = separator < 0 ? key : key[..separator];
        string label = known == AnyKey ? "Any" : string.Join(" + ", known.Split('+').Select(Tag));
        return separator < 0 ? label
            : known == AnyKey ? char.ToUpperInvariant(AuthoredLabel[0]) + AuthoredLabel[1..]
            : $"{label} + {AuthoredLabel}";
    }

    /// <summary>A tag as words: <c>consumer_staples</c> is <c>consumer staples</c>; short market codes are upper case.</summary>
    public static string Tag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        return tag.Length <= 3 ? tag.ToUpperInvariant() : tag.Replace('_', ' ');
    }

    private bool IsKnown(ContextDimension dimension, string tag) =>
        dimension == ContextDimension.Regime || directory.Tags(dimension).Contains(tag, StringComparer.Ordinal);
}
