// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeEdgeStore : IEdgeStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(EdgeType, NodeRef, NodeRef), Edge> _edges = [];

    public IReadOnlyCollection<Edge> All { get { lock (_gate) { return [.. _edges.Values]; } } }

    /// <summary>When set, runs once before the next <see cref="AddAsync"/> stores its edge, to interleave another request.</summary>
    public Func<Edge, Task>? BeforeNextAdd { get => _beforeNextAdd; set => _beforeNextAdd = value; }

    private Func<Edge, Task>? _beforeNextAdd;

    public async Task AddAsync(Edge edge, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _beforeNextAdd, null) is { } before)
        {
            await before(edge);
        }

        lock (_gate)
        {
            _edges.TryAdd((edge.Type, edge.From, edge.To), edge);
        }
    }

    /// <summary>How many edges outgoing-edge listings have returned, over all pages.</summary>
    public int OutgoingListed => Volatile.Read(ref _outgoingListed);

    private int _outgoingListed;

    public Task<Edge?> GetAsync(EdgeType type, NodeRef from, NodeRef target, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_edges.GetValueOrDefault((type, from, target)));
        }
    }

    /// <summary>When set, runs once before the next outgoing listing of its edge type, to interleave another request.</summary>
    public (EdgeType Type, Func<Task> Run)? BeforeNextListOutgoing { get; set; }

    public async Task<Page<Edge>> ListOutgoingAsync(NodeRef from, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        if (BeforeNextListOutgoing is { } before && before.Type == type)
        {
            BeforeNextListOutgoing = null;
            await before.Run();
        }

        ThrowIfDamaged(type);
        Page<Edge> page = Paged(All.Where(e => e.From == from && (type is null || e.Type == type)), e => e.To, limit, continuationToken);
        Interlocked.Add(ref _outgoingListed, page.Items.Count);
        return page;
    }

    /// <summary>How many empty pages, each with a token, every incoming listing starts with, as a store may answer.</summary>
    public int EmptyIncomingPages { get; set; }

    /// <summary>How many pages incoming listings have read.</summary>
    public int IncomingReads { get; private set; }

    public async Task<Page<Edge?>> ListOutgoingRowsAsync(NodeRef from, EdgeType type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Page<Edge> page = await ListOutgoingAsync(from, type, limit, continuationToken, cancellationToken);
        return new Page<Edge?>([.. page.Items.Select(e => DamagedTo.Contains(e.To) || e.Validate().Count > 0 ? null : e)], page.ContinuationToken);
    }

    /// <summary>When set, every listing of this edge type fails, as a list holding a damaged row does.</summary>
    public (EdgeType Type, Exception Failure)? FailListOf { get; set; }

    private void ThrowIfDamaged(EdgeType? type)
    {
        if (FailListOf is { } fail && fail.Type == type)
        {
            throw fail.Failure;
        }
    }

    /// <summary>When set, a page holds at most this many edges while more follow, as storage may answer.</summary>
    public int? ShortPage { get; set; }

    /// <summary>How many pages of edges have been listed.</summary>
    public int PagesListed => Volatile.Read(ref _pagesListed);

    private int _pagesListed;

    /// <summary>The edges from these nodes are damaged: a listing by row returns null for them, and the other incoming listing fails.</summary>
    public HashSet<NodeRef> DamagedFrom { get; } = [];

    /// <summary>The edges to these nodes are damaged: an outgoing listing by row returns null for them.</summary>
    public HashSet<NodeRef> DamagedTo { get; } = [];

    /// <summary>How many edges have been listed, over all pages.</summary>
    public int RowsListed => Volatile.Read(ref _rowsListed);

    private int _rowsListed;

    public Task<Page<Edge>> ListIncomingAsync(NodeRef target, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ThrowIfDamaged(type);
        const string Empty = "empty:";
        IncomingReads++;
        int served = continuationToken is null ? 0
            : continuationToken.StartsWith(Empty, StringComparison.Ordinal) ? int.Parse(continuationToken[Empty.Length..], System.Globalization.CultureInfo.InvariantCulture)
            : int.MaxValue;
        if (served < EmptyIncomingPages)
        {
            return Task.FromResult(new Page<Edge>([], Empty + (served + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        Page<Edge> page = Incoming(target, type, limit, served == int.MaxValue ? continuationToken : null);
        return page.Items.Any(e => DamagedFrom.Contains(e.From)) ? throw new InvalidDataException("An edge does not read.") : Task.FromResult(page);
    }

    public Task<Page<Edge?>> ListIncomingRowsAsync(NodeRef target, EdgeType type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ThrowIfDamaged(type);
        Page<Edge> page = Incoming(target, type, limit, continuationToken);
        return Task.FromResult(new Page<Edge?>([.. page.Items.Select(e => DamagedFrom.Contains(e.From) || e.Validate().Count > 0 ? null : e)], page.ContinuationToken));
    }

    private Page<Edge> Incoming(NodeRef target, EdgeType? type, int limit, string? continuationToken) =>
        Paged(All.Where(e => e.To == target && (type is null || e.Type == type)), e => e.From, limit, continuationToken);

    // Pages by edge type, then the other end's ID, as both storage adapters do; the token is the offset of the next page, as opaque to callers as a real one.
    private Page<Edge> Paged(IEnumerable<Edge> found, Func<Edge, NodeRef> otherEnd, int limit, string? continuationToken)
    {
        Interlocked.Increment(ref _pagesListed);
        limit = Math.Min(limit, ShortPage ?? limit);
        List<Edge> matches = [.. found.OrderBy(e => e.Type).ThenBy(e => otherEnd(e).ToString(), StringComparer.Ordinal)];
        int offset = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        string? next = offset + limit < matches.Count ? (offset + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        Page<Edge> page = new([.. matches.Skip(offset).Take(limit)], next);
        Interlocked.Add(ref _rowsListed, page.Items.Count);
        return page;
    }
}
