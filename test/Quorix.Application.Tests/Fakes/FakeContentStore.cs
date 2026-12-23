// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

internal sealed class FakeContentStore : IContentStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<QxId, (Critique Critique, ContentHash Hash)> _critiques = [];
    private readonly Dictionary<QxId, (Retrospective Retrospective, ContentHash Hash)> _retrospectives = [];
    private readonly Dictionary<VersionRef, Retrospective> _reservations = [];
    private readonly Dictionary<QxId, DateTimeOffset> _listedAt = [];
    private readonly HashSet<QxId> _unlisted = [];
    private int _failNextRetrospectivePublish;
    private int _critiqueReads;

    /// <summary>The clock that stamps a critique's listing entry.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>
    /// Makes the next publish of <paramref name="critiqueId"/> store the critique without its listing entry,
    /// as a crash between the home write and the listing would; publishing it again writes the entry then.
    /// </summary>
    public void SkipListingOnce(QxId critiqueId)
    {
        lock (_gate)
        {
            _unlisted.Add(critiqueId);
        }
    }

    /// <summary>The retrospectives reserved per thesis version, published or not.</summary>
    public IReadOnlyCollection<Retrospective> Reserved { get { lock (_gate) { return [.. _reservations.Values]; } } }

    /// <summary>Makes the next retrospective publish throw before writing, as a storage fault would.</summary>
    public void FailNextRetrospectivePublish() => Interlocked.Exchange(ref _failNextRetrospectivePublish, 1);

    public IReadOnlyCollection<Retrospective> Retrospectives { get { lock (_gate) { return [.. _retrospectives.Values.Select(v => v.Retrospective)]; } } }

    public IReadOnlyCollection<Critique> Critiques { get { lock (_gate) { return [.. _critiques.Values.Select(v => v.Critique)]; } } }

    public Task<WriteOutcome> PublishCritiqueAsync(Critique critique, ContentHash hash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_critiques.TryGetValue(critique.Id, out (Critique Critique, ContentHash Hash) existing))
            {
                // A republish repairs a missing listing entry and keeps an existing one's time.
                if (existing.Hash == hash)
                {
                    _listedAt.TryAdd(critique.Id, Clock.GetUtcNow());
                }

                return Task.FromResult(existing.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _critiques[critique.Id] = (critique, hash);
            if (!_unlisted.Remove(critique.Id))
            {
                _listedAt.TryAdd(critique.Id, Clock.GetUtcNow());
            }

            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<WriteOutcome> PublishRetrospectiveAsync(Retrospective retrospective, ContentHash hash, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _failNextRetrospectivePublish, 0) == 1)
        {
            throw new IOException("Injected retrospective publish failure.");
        }

        lock (_gate)
        {
            if (_retrospectives.TryGetValue(retrospective.Id, out (Retrospective Retrospective, ContentHash Hash) existing))
            {
                return Task.FromResult(existing.Hash == hash ? WriteOutcome.AlreadyExists : WriteOutcome.Conflict);
            }

            _retrospectives[retrospective.Id] = (retrospective, hash);
            return Task.FromResult(WriteOutcome.Created);
        }
    }

    public Task<Retrospective> ReserveRetrospectiveAsync(Retrospective retrospective, ContentHash hash, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_reservations.TryAdd(retrospective.Thesis, retrospective) ? retrospective : _reservations[retrospective.Thesis]);
        }
    }

    /// <summary>How often a critique was read by its ID.</summary>
    public int CritiqueReads => _critiqueReads;

    /// <summary>While set, this critique's row does not read, as a malformed one would not.</summary>
    public QxId? DamagedCritique { get; set; }

    /// <summary>While set, storage is away whenever this critique is read by its ID.</summary>
    public QxId? FaultOnCritique { get; set; }

    public Task<Critique?> GetCritiqueAsync(QxId critiqueId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _critiqueReads);
        if (FaultOnCritique == critiqueId)
        {
            throw new IOException("Storage is away.");
        }

        if (DamagedCritique == critiqueId)
        {
            throw new InvalidDataException("A stored critique does not read.");
        }

        lock (_gate)
        {
            return Task.FromResult(_critiques.TryGetValue(critiqueId, out (Critique Critique, ContentHash Hash) v) ? v.Critique : null);
        }
    }

    public Task<ContentHash?> GetCritiqueHashAsync(QxId critiqueId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_critiques.TryGetValue(critiqueId, out (Critique Critique, ContentHash Hash) v) ? v.Hash : (ContentHash?)null);
        }
    }

    /// <summary>How many retrospectives have been read by ID.</summary>
    public int RetrospectiveReads => Volatile.Read(ref _retrospectiveReads);

    private int _retrospectiveReads;

    public Task<Retrospective?> GetRetrospectiveAsync(QxId retrospectiveId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _retrospectiveReads);
        lock (_gate)
        {
            return Task.FromResult(_retrospectives.TryGetValue(retrospectiveId, out (Retrospective Retrospective, ContentHash Hash) v) ? v.Retrospective : null);
        }
    }

    public Task<ContentHash?> GetRetrospectiveHashAsync(QxId retrospectiveId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_retrospectives.TryGetValue(retrospectiveId, out (Retrospective Retrospective, ContentHash Hash) v) ? v.Hash : (ContentHash?)null);
        }
    }

    /// <summary>How many critique-list pages have been read.</summary>
    public int CritiqueListReads => Volatile.Read(ref _critiqueListReads);

    private int _critiqueListReads;

    public Task<Page<StoredCritique>> ListCritiquesAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _critiqueListReads);
        lock (_gate)
        {
            return Task.FromResult(new Page<StoredCritique>(
                [.. _critiques.Values.Select(v => v.Critique).Where(c => c.Target == target && _listedAt.ContainsKey(c.Id)).OrderBy(c => c.Id).Select(c => c.Id == DamagedCritique
                    ? new StoredCritique(c.Id, null, nameof(InvalidDataException))
                    : new StoredCritique(c.Id, new Listed<Critique>(c, _listedAt[c.Id])))],
                null));
        }
    }

    /// <summary>When set, listing a thesis's retrospectives fails, as a list naming a damaged one does.</summary>
    public Exception? FailListingRetrospectives { get; set; }

    /// <summary>When set, a page holds at most this many retrospectives while more follow, as storage may answer.</summary>
    public int? ShortRetrospectivePage { get; set; }

    // Paged as the stores page: in key order, the token naming the last item returned.
    public Task<Page<Retrospective>> ListRetrospectivesAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        if (FailListingRetrospectives is { } failure)
        {
            throw failure;
        }

        List<Retrospective> matches = [.. Retrospectives
            .Where(r => r.Thesis.Id == thesisId && (continuationToken is null || string.CompareOrdinal(r.Id.ToString(), continuationToken) > 0))
            .OrderBy(r => r.Id.ToString(), StringComparer.Ordinal)];
        List<Retrospective> page = [.. matches.Take(limit)];
        return Task.FromResult(new Page<Retrospective>(page, matches.Count > limit ? page[^1].Id.ToString() : null));
    }

    /// <summary>Entries of the lists of retrospectives beside the stored ones: under a thesis, an ID it should not name, or null for one that does not read.</summary>
    public List<(QxId Thesis, QxId? Id)> StrayRetrospectives { get; } = [];

    /// <summary>How many entries <see cref="ListRetrospectiveIdsAsync"/> has returned, over all pages.</summary>
    public int RetrospectiveIdsListed { get; private set; }

    // The strays come first; the token is the offset of the next page.
    public Task<Page<QxId?>> ListRetrospectiveIdsAsync(QxId thesisId, int limit, string? continuationToken, CancellationToken cancellationToken)
    {
        if (FailListingRetrospectives is { } failure)
        {
            throw failure;
        }

        List<QxId?> ids =
        [
            .. StrayRetrospectives.Where(s => s.Thesis == thesisId).Select(s => s.Id),
            .. Retrospectives.Where(r => r.Thesis.Id == thesisId).Select(r => r.Id).OrderBy(id => id).Select(id => (QxId?)id),
        ];
        int offset = continuationToken is null ? 0 : int.Parse(continuationToken, System.Globalization.CultureInfo.InvariantCulture);
        int next = offset + Math.Min(limit, ShortRetrospectivePage ?? limit);
        List<QxId?> page = ids[Math.Min(offset, ids.Count)..Math.Min(next, ids.Count)];
        RetrospectiveIdsListed += page.Count;
        return Task.FromResult(new Page<QxId?>(page, next < ids.Count ? next.ToString(System.Globalization.CultureInfo.InvariantCulture) : null));
    }
}
