// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Theses and their resolutions as readers may see them, cached for one lifetime scope. Theses by banned
/// or unclaimed agents are dropped; quarantined ones, and those of a quarantined author, are kept and
/// flagged. Not thread-safe.
/// </summary>
public sealed partial class PublicTheses(
    IThesisStore theses,
    IContentStore content,
    ReadVisibility visibility,
    CritiqueTargets critiqueTargets,
    MarketPrices prices,
    ILogger<PublicTheses> logger)
{
    /// <summary>The most theses read per instrument or agent for one view; older ones are left out.</summary>
    public const int MaxListed = 200;

    /// <summary>Listing reads in flight at once in <see cref="WithListedThesisAsync"/>.</summary>
    public const int MaxConcurrentListings = 16;

    /// <summary>The most critiques read for one target.</summary>
    public const int MaxCritiques = 200;

    /// <summary>The most versions of one thesis whose verdicts track records count, newest first; matches the thesis page's list.</summary>
    public const int MaxHistoryVersions = 20;

    private const int PageSize = 100;

    private readonly Dictionary<VersionRef, IReadOnlyList<ClaimResolution>> _resolutions = [];
    private readonly Dictionary<NodeRef, IReadOnlyList<Critique>> _critiques = [];
    private readonly HashSet<object> _cut = [];
    private readonly Dictionary<QxId, IReadOnlyList<ResolvedClaim>> _history = [];
    private readonly Dictionary<QxId, DateTimeOffset> _critiqueListedAt = [];

    /// <summary>The latest version of a thesis, or null when it is absent or its author is not shown.</summary>
    public async Task<VisibleThesis?> GetAsync(QxId thesisId, int? version, CancellationToken cancellationToken) =>
        await theses.GetAsync(thesisId, version, cancellationToken) is { } thesis ? await VisibleAsync(thesis, cancellationToken) : null;

    /// <summary>Latest versions of the visible theses on an instrument, newest first, at most <see cref="MaxListed"/>.</summary>
    public Task<IReadOnlyList<VisibleThesis>> OnInstrumentAsync(InstrumentRef instrument, CancellationToken cancellationToken) =>
        CollectAsync(instrument, (limit, token) => theses.ListByInstrumentAsync(instrument, limit, token, cancellationToken), cancellationToken);

    /// <summary>
    /// Those of <paramref name="instruments"/> that have a listed thesis, visible or not, in the same order. One read
    /// each, <see cref="MaxConcurrentListings"/> at a time, so that many listings without a thesis cost little time.
    /// </summary>
    public async Task<IReadOnlyList<Instrument>> WithListedThesisAsync(IReadOnlyList<Instrument> instruments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instruments);
        bool[] listed = new bool[instruments.Count];
        await Parallel.ForAsync(
            0,
            instruments.Count,
            new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentListings, CancellationToken = cancellationToken },
            async (i, ct) =>
            {
                // Only the store, which many requests share, is used here: nothing else in this class is thread-safe.
                Page<Listed<Thesis>> page = await theses.ListByInstrumentAsync(instruments[i].Ref, 1, null, ct);
                listed[i] = page.Items.Count > 0 || page.ContinuationToken is not null;
            });
        return [.. instruments.Where((_, i) => listed[i])];
    }

    /// <summary>Latest versions of an agent's visible theses, newest first, at most <see cref="MaxListed"/>.</summary>
    public Task<IReadOnlyList<VisibleThesis>> ByAgentAsync(QxId agentId, CancellationToken cancellationToken) =>
        CollectAsync(agentId, (limit, token) => theses.ListByAgentAsync(agentId, limit, token, cancellationToken), cancellationToken);

    /// <summary>
    /// The newest <paramref name="count"/> of <see cref="ByAgentAsync"/>. It stops at the last one it returns, because telling whether
    /// a thesis may be shown can cost reads for its instrument.
    /// </summary>
    public Task<IReadOnlyList<VisibleThesis>> NewestByAgentAsync(QxId agentId, int count, CancellationToken cancellationToken) =>
        CollectAsync(agentId, (limit, token) => theses.ListByAgentAsync(agentId, limit, token, cancellationToken), cancellationToken, count);

    /// <summary>True when the last <see cref="OnInstrumentAsync"/> for the instrument stopped at <see cref="MaxListed"/> with more stored.</summary>
    public bool IsCut(InstrumentRef instrument) => _cut.Contains(instrument);

    /// <summary>True when the last <see cref="ByAgentAsync"/> for the agent stopped at <see cref="MaxListed"/> with more stored.</summary>
    public bool IsCut(QxId agentId) => _cut.Contains(agentId);

    /// <summary>True when <see cref="CritiquesAsync"/> for the target stopped at <see cref="MaxCritiques"/> with more stored, or left out one that cannot be read.</summary>
    public bool IsCut(NodeRef target) => _cut.Contains(target);

    /// <summary>
    /// The resolution job's latest check of each claim of the version that has no verdict and whose deadline has passed
    /// (no other claim can have one); one storage read, and none when no claim qualifies. Never asks a data source.
    /// </summary>
    public async Task<IReadOnlyList<ClaimCheck>> ChecksAsync(Thesis thesis, IReadOnlyList<ClaimResolution> verdicts, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        ArgumentNullException.ThrowIfNull(verdicts);
        return thesis.Claims.Any(c => c.By <= now && !verdicts.Any(v => v.ClaimId == c.Id))
            ? await theses.GetClaimChecksAsync(thesis.Ref, cancellationToken)
            : [];
    }

    /// <summary>The verdicts recorded for a version's claims.</summary>
    public Task<IReadOnlyList<ClaimResolution>> ResolutionsAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return ResolutionsAsync(thesis.Ref, cancellationToken);
    }

    /// <summary>The verdicts recorded for a version's claims, by reference; the version need not be the latest.</summary>
    public async Task<IReadOnlyList<ClaimResolution>> ResolutionsAsync(VersionRef version, CancellationToken cancellationToken)
    {
        if (!_resolutions.TryGetValue(version, out IReadOnlyList<ClaimResolution>? found))
        {
            found = await theses.GetResolutionsAsync(version, cancellationToken);
            _resolutions[version] = found;
        }

        return found;
    }

    /// <summary>
    /// The verdicts a version's claims had at <paramref name="at"/>. Read apart from <see cref="ResolutionsAsync(VersionRef, CancellationToken)"/>
    /// only when one was decided since, because an official verdict may have replaced the trusted verifiers' of that time.
    /// </summary>
    public async Task<IReadOnlyList<ClaimResolution>> ResolutionsAsOfAsync(Thesis version, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        IReadOnlyList<ClaimResolution> now = await ResolutionsAsync(version, cancellationToken);
        return now.All(v => v.ResolvedAt <= at) ? now : await theses.GetResolutionsAsOfAsync(version.Ref, at, cancellationToken);
    }

    /// <summary>
    /// The verdicts recorded on the latest <see cref="MaxHistoryVersions"/> versions of the thesis, with
    /// their claims, in version order. A revision keeps its earlier versions' verdicts (INV-6); the market map's
    /// recently resolved list reads this (track records come from the maintained tallies,
    /// <see cref="ITrackRecordStore"/>, which count every version). One range read for the verdicts plus one read
    /// per earlier version that has one, so at most <see cref="MaxHistoryVersions"/> reads per thesis; verdicts on
    /// older versions are left out of that list.
    /// </summary>
    public async Task<IReadOnlyList<ResolvedClaim>> HistoryAsync(Thesis latest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(latest);
        if (_history.TryGetValue(latest.Id, out IReadOnlyList<ResolvedClaim>? cached))
        {
            return cached;
        }

        List<ResolvedClaim> found = [];
        foreach (IGrouping<int, ClaimResolution> version in (await theses.GetResolutionsFromAsync(latest.Id, latest.Version - MaxHistoryVersions + 1, cancellationToken)).Select(l => l.Item).GroupBy(r => r.Thesis.Version))
        {
            Thesis? stored = version.Key == latest.Version ? latest : await theses.GetAsync(latest.Id, version.Key, cancellationToken);
            foreach (ClaimResolution resolution in version)
            {
                if (stored?.Claims.FirstOrDefault(c => c.Id == resolution.ClaimId) is { } claim)
                {
                    found.Add(new ResolvedClaim(stored, claim, resolution));
                }
            }
        }

        _history[latest.Id] = found;
        return found;
    }

    /// <summary>
    /// The version of the thesis that was the latest at <paramref name="at"/>, or null when none was published by then.
    /// Versions are stamped in order, so an earlier one is found by halving the range: about five reads for thirty versions,
    /// and none when the latest version is old enough or the only one. Two servers' clocks can stamp versions published
    /// moments apart in the wrong order; when <paramref name="at"/> falls between those stamps, a neighbour is returned.
    /// </summary>
    public async Task<Thesis?> AsOfAsync(Thesis latest, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(latest);
        if (latest.PublishedAt <= at)
        {
            return latest;
        }

        Thesis? found = null;
        int low = 1;
        int high = latest.Version - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            Thesis version = await theses.GetAsync(latest.Id, middle, cancellationToken)
                ?? throw new InvalidDataException($"Version {middle} of thesis {latest.Id} is not stored.");
            if (version.PublishedAt <= at)
            {
                found = version;
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return found;
    }

    /// <summary>When a critique returned by <see cref="CritiquesAsync"/> was first listed on its target (see <see cref="Listed{T}"/>).</summary>
    public DateTimeOffset CritiqueListedAt(Critique critique)
    {
        ArgumentNullException.ThrowIfNull(critique);
        return _critiqueListedAt[critique.Id];
    }

    /// <summary>
    /// The server-stamped entry, or null before it is stamped or when it may not be shown (<see cref="MarketPrices.ShownEntry"/>).
    /// </summary>
    public async Task<PriceObservation?> EntryAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);

        // The market's rights first, so a market whose prices may never be shown costs no read; then the entry's source.
        return prices.CanDisplay(thesis.Instrument.Market)
            ? prices.ShownEntry(thesis.Instrument.Market, await theses.GetEntryAsync(thesis.Ref, cancellationToken))
            : null;
    }

    /// <summary>
    /// Critiques of a target readers may see, by authors who are shown, oldest first, at most <see cref="MaxCritiques"/>.
    /// While the target's own text is withheld (<paramref name="targetWithheld"/>, which the caller has already read)
    /// every one is flagged, as <see cref="CritiqueTarget.Withheld"/> says. A critique whose row, author or moderation does not
    /// read is logged and left out, and so are all of them when the target's moderation does not read, also when a
    /// quarantine elsewhere already withholds the text. A reply also follows the critiques above it
    /// (<see cref="CritiqueTargets.OfParentsAsync"/>); one whose parents cannot be read is logged and left out.
    /// </summary>
    public async Task<IReadOnlyList<(Critique Critique, PublicAuthor Author, bool Quarantined)>> CritiquesAsync(NodeRef target, bool targetWithheld, CancellationToken cancellationToken)
    {
        // Read even when the target's author is quarantined, which the caller's flag does not tell apart.
        if (!await ReadsAsync(target, () => visibility.IsQuarantinedAsync(target, cancellationToken)))
        {
            _cut.Add(target);
            return [];
        }

        if (!_critiques.TryGetValue(target, out IReadOnlyList<Critique>? stored))
        {
            List<Critique> all = [];
            string? token = null;
            int pages = 0;
            do
            {
                Page<StoredCritique> page = await content.ListCritiquesAsync(target, PageSize, token, cancellationToken);
                foreach (StoredCritique row in page.Items)
                {
                    if (row.Entry is { } listed)
                    {
                        all.Add(listed.Item);
                        _critiqueListedAt[listed.Item.Id] = listed.ListedAt;
                    }
                    else
                    {
                        LogUnreadable(logger, (row.Id is { } id ? new NodeRef(NodeType.Critique, id) : target).ToString(), row.Failure ?? "Unknown");
                        _cut.Add(target);
                    }
                }

                token = page.ContinuationToken;
            }
            while (token is not null && all.Count < MaxCritiques && ++pages < MaxCritiques / PageSize * 4);

            if (token is not null || all.Count > MaxCritiques)
            {
                _cut.Add(target);
            }

            stored = all.Count > MaxCritiques ? all[..MaxCritiques] : all;
            _critiques[target] = stored;
            critiqueTargets.Know(stored);
        }

        List<(Critique, PublicAuthor, bool)> visible = [];
        foreach (Critique critique in stored)
        {
            NodeRef node = new(NodeType.Critique, critique.Id);
            if (!await ReadsAsync(node, async () =>
            {
                if (await visibility.AuthorAsync(critique.AgentId, cancellationToken) is { } author)
                {
                    bool withheld = await critiqueTargets.IsWithheldAsync(node, author, cancellationToken);
                    if (await ParentsAsync(target, critique, cancellationToken) is var parents and not CritiqueTarget.Hidden)
                    {
                        visible.Add((critique, author, withheld || targetWithheld || parents == CritiqueTarget.Withheld));
                    }
                }
            }))
            {
                _cut.Add(target);
            }
        }

        return visible;
    }

    private async Task<CritiqueTarget> ParentsAsync(NodeRef target, Critique critique, CancellationToken cancellationToken)
    {
        try
        {
            return await critiqueTargets.OfParentsAsync(critique, cancellationToken) ?? CritiqueTarget.Hidden;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadableParent(logger, new NodeRef(NodeType.Critique, critique.Id).ToString(), exception.GetType().Name);
            _cut.Add(target);
            return CritiqueTarget.Hidden;
        }
    }

    // False when the node's own data does not read; a storage fault goes on to the caller.
    private async Task<bool> ReadsAsync(NodeRef node, Func<Task> read)
    {
        try
        {
            await read();
            return true;
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadable(logger, node.ToString(), exception.GetType().Name);
            return false;
        }
    }

    // By type only: an exception's message can hold what an agent wrote.
    [LoggerMessage(EventId = 3115, Level = LogLevel.Error, Message = "Critique list: a critique that {Reply} answers cannot be read ({Failure}); the reply is left out.")]
    private static partial void LogUnreadableParent(ILogger logger, string reply, string failure);

    [LoggerMessage(EventId = 3117, Level = LogLevel.Error, Message = "Critique list: {Node} cannot be read ({Failure}); it is left out, or the critiques of it are.")]
    private static partial void LogUnreadable(ILogger logger, string node, string failure);

    /// <summary>The thesis with its author, or null when the author is not shown or the listing of its instrument was removed.</summary>
    public async Task<VisibleThesis?> VisibleAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        return await visibility.AuthorOfAsync(thesis, cancellationToken) is { } author
            ? new VisibleThesis(thesis, author, await visibility.IsWithheldAsync(new NodeRef(NodeType.Thesis, thesis.Id), author, cancellationToken))
            : null;
    }

    private async Task<IReadOnlyList<VisibleThesis>> CollectAsync(object source, Func<int, string?, Task<Page<Listed<Thesis>>>> list, CancellationToken cancellationToken, int? enough = null)
    {
        List<VisibleThesis> visible = [];
        string? token = null;
        int read = 0;
        int pages = 0;
        do
        {
            Page<Listed<Thesis>> page = await list(Math.Min(PageSize, MaxListed - read), token);
            read += page.Items.Count;
            foreach (Listed<Thesis> listed in page.Items)
            {
                if (await VisibleAsync(listed.Item, cancellationToken) is { } shown)
                {
                    visible.Add(shown with { ListedAt = listed.ListedAt });
                    if (visible.Count == enough)
                    {
                        // Whether more is stored was not asked, so nothing is said about a cut.
                        return visible;
                    }
                }
            }

            token = page.ContinuationToken;
        }
        while (token is not null && read < MaxListed && ++pages < MaxListed / PageSize * 4);

        if (token is not null)
        {
            _cut.Add(source);
        }
        else
        {
            _cut.Remove(source);
        }

        return visible;
    }
}
