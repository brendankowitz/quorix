// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Reads;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Search;

/// <summary>
/// Writes an item's words to the search index from its latest stored version. Safe to repeat and to run twice at once:
/// after writing it reads the version again and goes round when a newer one landed meanwhile, and the index never lets an
/// older version replace a newer one's row, so a writer that stops half way cannot undo another's. It decides nothing
/// about visibility; a banned or quarantined item is indexed like any other and hidden when a search is read, so
/// lifting the sanction needs no write.
/// </summary>
public sealed class SearchIndexer(
    IThesisStore theses,
    IStrategyStore strategies,
    ILearningStore learnings,
    ISearchWordStore index,
    InstrumentDirectory instruments)
{
    /// <summary>The most versions one call writes before it gives up and leaves the item to a retry.</summary>
    public const int MaxRounds = 3;

    /// <summary>True for the node types keyword search reads from the index.</summary>
    public static bool Indexes(NodeType type) => type is NodeType.Thesis or NodeType.Strategy or NodeType.Learning;

    private readonly string _vocabulary = VocabularyOf(instruments);

    /// <summary>
    /// Names what decides the rows besides the items: the word rules and the vocabulary. A rebuild that began under
    /// another one starts over.
    /// </summary>
    public string Generation => $"{SearchWords.RulesVersion}-{_vocabulary}";

    /// <summary>Names the vocabulary, for <see cref="SearchEntry.Vocabulary"/>: two with the same tags have the same name.</summary>
    public static string VocabularyOf(InstrumentDirectory instruments)
    {
        ArgumentNullException.ThrowIfNull(instruments);
        IEnumerable<string> tags = Enum.GetValues<ContextDimension>()
            .Select(d => $"{d}={string.Join(',', instruments.Tags(d).Order(StringComparer.Ordinal))}");
        return ContentHash.Of(Encoding.UTF8.GetBytes(string.Join(';', tags))).Value[..12];
    }

    /// <summary>Indexes <paramref name="node"/>; false when its latest version is not stored, before or after the write.</summary>
    /// <exception cref="SearchItemUnreadableException">The item's stored data is damaged.</exception>
    /// <exception cref="InvalidOperationException">New versions kept landing for <see cref="MaxRounds"/> rounds.</exception>
    public async Task<bool> IndexAsync(NodeRef node, CancellationToken cancellationToken)
    {
        if (await LoadAsync(node, cancellationToken) is not { } item)
        {
            return false;
        }

        for (int round = 0; round < MaxRounds; round++)
        {
            await index.SaveAsync(item.Entry, [.. item.Document.Words.Select(SearchWords.Key)], cancellationToken);
            if (node.Type == NodeType.Learning)
            {
                return true;
            }

            if (await LoadAsync(node, cancellationToken) is not { } latest)
            {
                return false;
            }

            if (latest.Document.Version == item.Document.Version)
            {
                return true;
            }

            item = latest;
        }

        throw new InvalidOperationException($"{node} changed in each of {MaxRounds} rounds of indexing; index it again.");
    }

    private async Task<(SearchEntry Entry, SearchDocument Document)?> LoadAsync(NodeRef node, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAsync(node, cancellationToken);
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            throw new SearchItemUnreadableException(node, exception);
        }
    }

    private async Task<(SearchEntry Entry, SearchDocument Document)?> ReadAsync(NodeRef node, CancellationToken cancellationToken)
    {
        switch (node.Type)
        {
            case NodeType.Thesis:
                return await theses.GetAsync(node.Id, null, cancellationToken) is { } t
                    ? (new SearchEntry(node, t.Version, t.AgentId, t.Instrument, Listed(t.Context), _vocabulary), SearchDocument.Of(t))
                    : null;
            case NodeType.Strategy:
                return await strategies.GetAsync(node.Id, null, cancellationToken) is { } s
                    ? (new SearchEntry(node, s.Version, s.AgentId, null, Listed(s.Context), _vocabulary), SearchDocument.Of(s))
                    : null;
            case NodeType.Learning:
                return await learnings.GetAsync(node.Id, cancellationToken) is { } l
                    ? (new SearchEntry(node, 1, l.AgentId, null, Listed(l.Context), _vocabulary), SearchDocument.Of(l))
                    : null;
            default:
                throw new ArgumentException($"Nodes of type {node.Type} are not in the search index.", nameof(node));
        }
    }

    // Only vocabulary tags can be filtered by, and an author may add up to 16 tags of their own per dimension, which
    // would otherwise be copied into every row.
    private Context Listed(Context context)
    {
        Context listed = Context.Any;
        foreach (ContextDimension dimension in Enum.GetValues<ContextDimension>())
        {
            string[] tags = [.. context[dimension].Intersect(instruments.Tags(dimension), StringComparer.Ordinal)];
            if (tags.Length > 0)
            {
                listed = listed.With(dimension, tags);
            }
        }

        return listed;
    }
}
