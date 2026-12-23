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

        Page<Edge> page = Paged(All.Where(e => e.From == from && (type is null || e.Type == type)), e => e.To, limit, continuationToken);
        Interlocked.Add(ref _outgoingListed, page.Items.Count);
        return page;
    }

    /// <summary>How many empty pages, each with a token, every incoming listing starts with, as a store may answer.</summary>
    public int EmptyIncomingPages { get; set; }

    /// <summary>How many pages incoming listings have read.</summary>
    public int IncomingReads { get; private set; }

    /// <summary>The edges from these nodes are damaged: a listing by row returns null for them, and the other incoming listing fails.</summary>
    public HashSet<NodeRef> DamagedFrom { get; } = [];

    public Task<Page<Edge>> ListIncomingAsync(NodeRef target, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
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
        Page<Edge> page = Incoming(target, type, limit, continuationToken);
        return Task.FromResult(new Page<Edge?>([.. page.Items.Select(e => DamagedFrom.Contains(e.From) ? null : e)], page.ContinuationToken));
    }

    private Page<Edge> Incoming(NodeRef target, EdgeType? type, int limit, string? continuationToken) =>
        Paged(All.Where(e => e.To == target && (type is null || e.Type == type)), e => e.From, limit, continuationToken);

    // Pages by edge type, then the other end's ID, as both storage adapters do; the token is the offset of the next page, as opaque to callers as a real one.
    private static Page<Edge> Paged(IEnumerable<Edge> found, Func<Edge, NodeRef> otherEnd, int limit, string? continuationToken)
    {
        List<Edge> matches = [.. found.OrderBy(e => e.Type).ThenBy(e => otherEnd(e).ToString(), StringComparer.Ordinal)];
        int offset = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        string? next = offset + limit < matches.Count ? (offset + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        return new Page<Edge>([.. matches.Skip(offset).Take(limit)], next);
    }
}
