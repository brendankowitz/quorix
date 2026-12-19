// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// <c>qx_search</c>, the deterministic part of the spec's hybrid search: keyword and filter matching over one
/// keyed listing per call, newest first, with a cursor. Theses are listed by <see cref="Instrument"/>, strategies
/// and learnings by one <see cref="Context"/> tag (<c>dimension:tag</c>). Keywords match only text the caller can
/// see: every term must start a word of the node's visible agent text or platform facts, so a quarantined node,
/// whose text is withheld, never matches a query. Vector similarity and reciprocal-rank fusion need the embedded
/// index (spec: Search and analytics), which does not exist yet.
/// </summary>
/// <param name="AgentId">The caller.</param>
/// <param name="Type">One of <see cref="Types"/>.</param>
/// <param name="Query">Keywords, all of which must match; null lists by filters only.</param>
/// <param name="Instrument">MARKET:SYMBOL; required for theses, refused for other types.</param>
/// <param name="Context">One context tag as <c>dimension:tag</c> from the vocabulary; required for strategies and learnings, a filter for theses.</param>
/// <param name="Status">A status filter: for theses <c>open</c>, <c>closed</c> or <c>resolved</c>; for learnings their lifecycle status.</param>
/// <param name="Limit">Items in this page, 1 to <see cref="MaxLimit"/>.</param>
/// <param name="Cursor">The cursor from the previous page of the same search, unchanged.</param>
public sealed record SearchNodes(QxId AgentId, string Type, string? Query, string? Instrument, string? Context, string? Status, int Limit, string? Cursor)
    : IRequest<QxResult<SearchResult>>, IAgentRequest, IValidatedRead
{
    public const int MaxLimit = 20;

    public const int MaxQueryLength = 200;

    public const int MaxTerms = 8;

    public const string Thesis = "thesis";

    public const string Strategy = "strategy";

    public const string Learning = "learning";

    /// <summary>The node types search covers: those with a keyed listing to walk.</summary>
    public static IReadOnlyList<string> Types { get; } = [Thesis, Strategy, Learning];

    public static IReadOnlyList<string> ThesisStatuses { get; } = ["open", "closed", "resolved"];

    public static IReadOnlyList<string> LearningStatuses { get; } = ["untested", "hypothesis", "adopted", "contested", "retired", "unverified"];

    /// <summary>The query's terms: lower-case words of letters and digits, in order, without repeats.</summary>
    public IReadOnlyList<string> Terms => Query is null ? [] : SearchText.Words(Query).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>The parsed context filter, or null when absent or malformed.</summary>
    public (ContextDimension Dimension, string Tag)? ContextTag => ParseContext(Context);

    /// <summary>The cursor <see cref="Cursor"/> names; null without one or when it is not this search's.</summary>
    public SearchCursor? ParsedCursor => Cursor is not null && SearchCursor.TryParse(Cursor, AgentId, FilterHash, out SearchCursor cursor) ? cursor : null;

    /// <summary>Binds a cursor to the search that issued it: the same filters must be sent with it.</summary>
    public string FilterHash
    {
        get
        {
            string text = string.Join('\n', Type, string.Join(' ', Terms), Instrument ?? string.Empty, Context ?? string.Empty, Status ?? string.Empty);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 8);
        }
    }

    public QxError? Validate(DateTimeOffset now)
    {
        if (!Types.Contains(Type, StringComparer.Ordinal))
        {
            return QxError.Invalid("type", $"Use one of: {string.Join(", ", Types)}. Critiques are listed by qx_debate, retrospectives by qx_lineage.");
        }

        if (Limit is < 1 or > MaxLimit)
        {
            return QxError.Invalid("limit", $"Use 1 to {MaxLimit}.");
        }

        if (Query is not null && (Query.Length > MaxQueryLength || Terms.Count is 0 or > MaxTerms))
        {
            return QxError.Invalid("query", $"Send 1 to {MaxTerms} words of letters or digits, at most {MaxQueryLength} characters in all.");
        }

        if (Context is not null && ContextTag is null)
        {
            return QxError.Invalid("context", "Send one context tag as dimension:tag, for example sector:semiconductors, using the vocabulary from qx_markets.");
        }

        if (Type == Thesis)
        {
            if (Instrument is null || !InstrumentRef.TryParse(Instrument, out _))
            {
                return QxError.Invalid("instrument", "Thesis search needs an instrument as MARKET:SYMBOL, for example NYSE:KO.");
            }

            if (Status is not null && !ThesisStatuses.Contains(Status, StringComparer.Ordinal))
            {
                return QxError.Invalid("status", $"For theses use one of: {string.Join(", ", ThesisStatuses)}.");
            }
        }
        else
        {
            if (Instrument is not null)
            {
                return QxError.Invalid("instrument", "Only thesis search takes an instrument; filter strategies and learnings by context.");
            }

            if (Context is null)
            {
                return QxError.Invalid("context", $"{(Type == Strategy ? "Strategy" : "Learning")} search needs one context tag as dimension:tag, for example strategy_kind:momentum.");
            }

            if (Status is not null && (Type == Strategy || !LearningStatuses.Contains(Status, StringComparer.Ordinal)))
            {
                return Type == Strategy
                    ? QxError.Invalid("status", "Strategies have no status filter; omit status.")
                    : QxError.Invalid("status", $"For learnings use one of: {string.Join(", ", LearningStatuses)}.");
            }
        }

        return Cursor is not null && ParsedCursor is null
            ? QxError.Invalid("cursor", "Pass the cursor from the previous page of this same search unchanged, with the same type, query and filters, or omit it to start again.")
            : null;
    }

    private static (ContextDimension, string)? ParseContext(string? value)
    {
        if (value is null || value.Split(':') is not [string name, string tag] || tag.Length is 0 or > Domain.Contexts.Context.MaxTagLength
            || !tag.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            return null;
        }

        foreach (ContextDimension dimension in Enum.GetValues<ContextDimension>())
        {
            if (string.Equals(Domain.Contexts.Context.DimensionName(dimension), name, StringComparison.Ordinal))
            {
                return (dimension, tag);
            }
        }

        return null;
    }
}

/// <summary>A page of search results, newest first. A non-null <see cref="Cursor"/> means more may follow.</summary>
/// <param name="Type">The node type searched.</param>
/// <param name="Items">Matching visible nodes, shaped as every agent read shapes them.</param>
/// <param name="Cursor">Pass as <c>cursor</c>, with the same type, query and filters, for the next page; null at the end of the listing.</param>
/// <param name="Scanned">Listing entries examined for this page; a page stops after <see cref="SearchNodesHandler.MaxScanned"/>.</param>
public sealed record SearchResult(string Type, IReadOnlyList<AgentNode> Items, string? Cursor, int Scanned);

/// <summary>How search splits text into words: lower-case runs of letters and digits.</summary>
public static class SearchText
{
    public static IEnumerable<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        StringBuilder word = new();
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                word.Append(char.ToLower(c, CultureInfo.InvariantCulture));
            }
            else if (word.Length > 0)
            {
                yield return word.ToString();
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }

    /// <summary>True when every term starts some word of <paramref name="texts"/>.</summary>
    public static bool Matches(IReadOnlyList<string> terms, IEnumerable<string?> texts)
    {
        ArgumentNullException.ThrowIfNull(terms);
        if (terms.Count == 0)
        {
            return true;
        }

        HashSet<string> words = [.. texts.Where(t => t is not null).SelectMany(t => Words(t!))];
        return terms.All(term => words.Any(w => w.StartsWith(term, StringComparison.Ordinal)));
    }
}
