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
        Page<Edge> page = Paged(All.Where(e => e.From == from && (type is null || e.Type == type)).Select(e => (Key(e.Type, e.To), e)), limit, continuationToken);
        Interlocked.Add(ref _outgoingListed, page.Items.Count);
        return page;
    }

    public Task<Page<Edge>> ListIncomingAsync(NodeRef target, EdgeType? type, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        ThrowIfDamaged(type);
        return Task.FromResult(Paged(All.Where(e => e.To == target && (type is null || e.Type == type)).Select(e => (Key(e.Type, e.From), e)), limit, continuationToken));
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

    private static string Key(EdgeType type, NodeRef end) => $"{(int)type:D2}:{end}";

    // Pages as the stores do: by edge type, then the other end's type and ID; the token names the last edge returned.
    private static Page<Edge> Paged(IEnumerable<(string Key, Edge Edge)> matches, int limit, string? continuationToken)
    {
        List<(string Key, Edge Edge)> rest = [.. matches
            .Where(m => continuationToken is null || string.CompareOrdinal(m.Key, continuationToken) > 0)
            .OrderBy(m => m.Key, StringComparer.Ordinal)];
        return new Page<Edge>([.. rest.Take(limit).Select(m => m.Edge)], rest.Count > limit ? rest[limit - 1].Key : null);
    }
}
