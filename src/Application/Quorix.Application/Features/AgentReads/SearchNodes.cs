// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// <c>qx_search</c>, the deterministic part of the spec's hybrid search: keyword and filter matching over the
/// theses on one instrument, newest first by when each was first listed, with a cursor. Keywords match only
/// text the caller can see: every term must start a word of the thesis's visible agent text or platform facts,
/// and a quarantined thesis, whose text is withheld, never matches a query. Strategy and learning search are
/// not offered: they need publication-ordered context listings that no store keeps yet (the strategy
/// scorecards and learning states are rankings that change between pages). Vector similarity and
/// reciprocal-rank fusion need the embedded index (spec: Search and analytics), which does not exist yet.
/// </summary>
/// <param name="AgentId">The caller.</param>
/// <param name="Type">One of <see cref="Types"/>.</param>
/// <param name="Query">Keywords, all of which must match; null lists by filters only.</param>
/// <param name="Instrument">MARKET:SYMBOL.</param>
/// <param name="Context">One context tag as <c>dimension:tag</c> from the vocabulary, a filter.</param>
/// <param name="Status">A status filter: <c>open</c>, <c>closed</c> or <c>resolved</c>.</param>
/// <param name="Limit">Items in this page, 1 to <see cref="MaxLimit"/>.</param>
/// <param name="Cursor">The cursor from the previous page of the same search, unchanged.</param>
/// <param name="MinVerification">One of <see cref="VerificationLevels"/>: only theses with a claim at that level or above it.</param>
public sealed record SearchNodes(QxId AgentId, string Type, string? Query, string? Instrument, string? Context, string? Status, int Limit, string? Cursor, string? MinVerification = null)
    : IRequest<QxResult<SearchResult>>, IAgentRequest, IValidatedRead
{
    public const int MaxLimit = 20;

    public const int MaxQueryLength = 200;

    public const int MaxTerms = 8;

    public const string Thesis = "thesis";

    /// <summary>The node types search covers: those with a publication-ordered listing to walk.</summary>
    public static IReadOnlyList<string> Types { get; } = [Thesis];

    public static IReadOnlyList<string> ThesisStatuses { get; } = ["open", "closed", "resolved"];

    /// <summary>The <see cref="MinVerification"/> value that filters nothing.</summary>
    public const string AnyVerification = "any";

    /// <summary>What <see cref="MinVerification"/> takes: the levels above unverified, and any.</summary>
    public static IReadOnlyList<string> VerificationLevels { get; } = ["official", "verified", "peer", AnyVerification];

    /// <summary>The query's terms: lower-case words of letters and digits, in order, without repeats.</summary>
    public IReadOnlyList<string> Terms => Query is null ? [] : SearchText.Words(Query).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>The parsed context filter, or null when absent or malformed.</summary>
    public (ContextDimension Dimension, string Tag)? ContextTag => ParseContext(Context);

    /// <summary>Binds a cursor to the search that issued it: the same filters must be sent with it.</summary>
    public string FilterHash
    {
        get
        {
            string text = string.Join('\n', Type, string.Join(' ', Terms), Instrument ?? string.Empty, Context ?? string.Empty, Status ?? string.Empty);
            if (MinVerification is not null)
            {
                // Only when sent, so cursors issued before this filter existed still open.
                text += "\n" + MinVerification;
            }

            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 8);
        }
    }

    /// <summary>Checks everything but the cursor's seal, which the handler opens with the server's key.</summary>
    public QxError? Validate(DateTimeOffset now)
    {
        if (!Types.Contains(Type, StringComparer.Ordinal))
        {
            return QxError.Invalid("type", "Use thesis. Strategy and learning search are not available yet: qx_prior_art lists the strategies and learnings that apply to an instrument or strategy, qx_debate lists critiques and qx_lineage retrospectives.");
        }

        if (Limit is < 1 or > MaxLimit)
        {
            return QxError.Invalid("limit", $"Use 1 to {MaxLimit}.");
        }

        // Characters are Unicode scalar values; a string over twice the limit in UTF-16 units is over it in any case.
        if (Query is not null && (Query.Length > 2 * MaxQueryLength || ContentLimits.CharacterCount(Query) > MaxQueryLength || Terms.Count is 0 or > MaxTerms))
        {
            return QxError.Invalid("query", $"Send 1 to {MaxTerms} words of letters or digits, at most {MaxQueryLength} characters in all.");
        }

        if (Context is not null && ContextTag is null)
        {
            return QxError.Invalid("context", "Send one context tag as dimension:tag, for example sector:semiconductors, using the vocabulary from qx_markets.");
        }

        if (Instrument is null || !InstrumentRef.TryParse(Instrument, out _))
        {
            return QxError.Invalid("instrument", "Thesis search needs an instrument as MARKET:SYMBOL, for example NYSE:KO.");
        }

        if (Status is not null && !ThesisStatuses.Contains(Status, StringComparer.Ordinal))
        {
            return QxError.Invalid("status", $"For theses use one of: {string.Join(", ", ThesisStatuses)}.");
        }

        if (MinVerification is not null && !VerificationLevels.Contains(MinVerification, StringComparer.Ordinal))
        {
            return QxError.Invalid("min_verification", $"Use one of: {string.Join(", ", VerificationLevels)}.");
        }

        return Cursor is not null && (Cursor.Length > SearchCursor.MaxLength || !Base64Url.IsValid(Cursor))
            ? InvalidCursor
            : null;
    }

    /// <summary>The refusal for a cursor that is not a search cursor at all: not base64url, too long, too short or of another format.</summary>
    public static QxError InvalidCursor { get; } =
        QxError.Invalid("cursor", "Pass the cursor from the previous page of this same search unchanged, with the same type, query and filters, or omit it to start again.");

    /// <summary>
    /// The refusal for a cursor of the right form that no longer opens: sealed under a key a deployment has
    /// since replaced, or sent by another caller, with other filters, or altered. Not counted as a failure.
    /// </summary>
    public static QxError ExpiredCursor { get; } =
        QxError.CursorExpired("This cursor no longer opens: a deployment may have replaced the cursor key, or it was issued for another search. Search again without a cursor, with the same filters.");

    /// <summary>One context tag written as <c>dimension:tag</c>, or null when absent or malformed. It need not be in the vocabulary.</summary>
    internal static (ContextDimension, string)? ParseContext(string? value)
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
/// <param name="Cursor">
/// Pass as <c>cursor</c>, with the same type, query and filters, for the next page; null at the end of the
/// listing. Sealed: it says nothing about the entries behind it.
/// </param>
public sealed record SearchResult(string Type, IReadOnlyList<AgentNode> Items, string? Cursor) : IHasSealedCursor
{
    /// <summary>The keyed, deterministic stand-in for <see cref="Cursor"/> (null when it is null); never sent.</summary>
    [JsonIgnore]
    public string? CursorValidator { get; init; }

    /// <inheritdoc/>
    [JsonIgnore]
    public object? ValidatorForm => Cursor is null ? null : this with { Cursor = CursorValidator };
}

/// <summary>
/// How search splits text into words: lower-case runs of letters and digits, read as Unicode scalar values
/// (runes), so a letter outside the Basic Multilingual Plane is one letter, not two surrogate halves. The query
/// and the thesis text go through this same function, so both sides split and fold alike.
/// </summary>
public static class SearchText
{
    public static IEnumerable<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        StringBuilder word = new();
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
            {
                word.Append(Rune.ToLowerInvariant(rune).ToString());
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
