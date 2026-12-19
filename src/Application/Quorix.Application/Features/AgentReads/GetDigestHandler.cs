// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Quorix.Application.Aggregates;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// What changed for the agent, oldest first: critiques of its theses by others, verdicts on its claims
/// (on every version, one event per version and resolution instant), retrospectives it came to owe (one
/// event per version, from the durable trigger history, delivered even if the retrospective was filed since), and
/// new theses or versions by others on instruments it has written about (every version published since the
/// cursor, not only the latest, up to <see cref="MaxVersions"/> per thesis). A versioned event's node is
/// that version.
/// <para>
/// Ordering invariant: an event's ordering time (<c>Seen</c>) is the latest of its own time and the
/// immutable first-stored or first-listed time of every record on the path that discovers and produces it
/// (the caller's own listing, the other side's listing, the verdict, the critique pointer, the trigger
/// history row). Stores keep those times across replays and repairs, so a record that lands late, at any
/// age, sorts after every cursor already returned, and a second repair does not deliver it again. An event
/// reachable through several paths is ordered by the earliest of them; if that path later disappears
/// (an obligation is reviewed) while a later one remains, the event can be delivered a second time.
/// Delivery guarantee: never lost; at least once; deduplicate by id. Every event becomes deliverable after
/// the last cursor; a repeat (only after a storage repair) carries the same <see cref="DigestItem.Id"/>, which
/// is derived only from what the event is about, never from ordering times. Exactly once would need
/// per-agent delivery state, which the digest does not keep. A record on a path with no stored time of its own is covered because it cannot become readable
/// after a record that has one: a critique's home is written before its pointer, a version's home within
/// <see cref="SettleTime"/> of its publication (the accepted-write replay abandons it after that), a
/// verdict only for a stored version, and a trigger's history row only after its obligation row.
/// <see cref="SettleTime"/> bounds only those in-flight writes and clock skew between the store and this
/// host: events seen less than that long ago are held back.
/// </para>
/// <para>
/// The cursor is the last item returned, or the settled time when a page was complete; without one the
/// digest starts <see cref="GetDigest.MaxLookback"/> back, and one older than that is refused as expired
/// (<see cref="QxErrorCodes.CursorExpired"/>) rather than silently moved forward past events it never saw. Its sources are bounded (<see cref="MaxOwnTheses"/>,
/// <see cref="MaxInstruments"/>, <see cref="MaxVersions"/> and the critique cap); when any bound cut
/// something off, <see cref="DigestResult.SourcesLimited"/> says so rather than omitting it silently.
/// </para>
/// <para>
/// Retrospectives owed come from the agent's append-only retrospective log (<see cref="IThesisStore.ListRetrospectiveLogAsync"/>)
/// once the retrospective indexes are ready (<see cref="AggregateFamily.RetrospectiveIndexes"/>): one entry per trigger,
/// keyed by the time it became readable, read in key order from the cursor, at most <see cref="GetDigest.MaxMaxItems"/>
/// plus one a call (reading on through short or empty service pages, at most <c>MaxLogPages</c> of them; a call that
/// read only empty pages returns its position with the log's token, so the next resumes the scan there). An entry's
/// time is its event's ordering time, so the log and the other events merge in one order; when the log goes on past
/// what was read, nothing past its last entry read is returned and the cursor stops there (or stays where it was when
/// nothing was read), so no entry is passed over. The log is never rewritten (a filed retrospective removes nothing from it), so no source moves between
/// pages. A version owes one retrospective however many triggers it has: an entry is delivered only when it is the
/// entry of the version's first history row (each history row names its entry's time), so a version killed before it
/// expires is delivered once, at the kill, and an entry whose history row was never written (a writer stopped between
/// the two; its replay logs the trigger again) or was written by a racing writer is passed over. Until the indexes are ready the log may lack older
/// triggers, so the digest reads owed retrospectives as before the log existed: the trigger histories of the agent's
/// theses, every version of every one of them (the review index may not list a review filed before it existed), and
/// of every version owing one now, each list read to its end, so the cursor never moves past anything they hold.
/// </para>
/// </summary>
public sealed class GetDigestHandler(PublicTheses theses, AgentNodes nodes, IThesisStore store, AggregateReadiness readiness, TimeProvider timeProvider)
    : IRequestHandler<GetDigest, QxResult<DigestResult>>
{
    /// <summary>Most of the agent's own theses looked at, most recent first.</summary>
    public const int MaxOwnTheses = 50;

    /// <summary>Most instruments whose new theses are looked at.</summary>
    public const int MaxInstruments = 10;

    /// <summary>Most versions per own thesis whose resolutions are looked at, newest first.</summary>
    public const int MaxVersions = 20;

    /// <summary>Page size of the agent's theses read before the retrospective log is ready.</summary>
    private const int LegacyPageSize = 100;

    /// <summary>Most service pages of the retrospective log one digest call reads.</summary>
    private const int MaxLogPages = 10;

    /// <summary>
    /// How long after it was seen an event is held back: <see cref="ReplayAcceptedWriteHandler.AbandonAfter"/>,
    /// the longest an accepted home write can still be in flight (a write started by the home-write deadline,
    /// under the storage retry policy, with clock skew). The digest is pulled every one to four hours, so the
    /// hold costs little latency.
    /// </summary>
    public static readonly TimeSpan SettleTime = ReplayAcceptedWriteHandler.AbandonAfter;

    public async Task<QxResult<DigestResult>> HandleAsync(GetDigest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (request.Validate(now) is { } invalid)
        {
            return QxResult.Failure<DigestResult>(invalid);
        }

        // A cursor is never older than the lookback here: an older one was refused as expired above.
        DigestCursor from = request.Cursor ?? new(request.AgentId, now - GetDigest.MaxLookback, string.Empty);
        DateTimeOffset settled = now - SettleTime;
        bool logged = await readiness.IsReadyAsync(AggregateFamily.RetrospectiveIndexes, cancellationToken);

        List<Event> events = [];
        Dictionary<QxId, int> triggerSources = [];
        Dictionary<QxId, DateTimeOffset> ownListedAt = [];
        IReadOnlyList<VisibleThesis> mine = await theses.ByAgentAsync(request.AgentId, cancellationToken);
        bool limited = theses.IsCut(request.AgentId) || mine.Count > MaxOwnTheses;
        IReadOnlyList<VisibleThesis> own = [.. mine.Take(MaxOwnTheses)];
        foreach (VisibleThesis shown in own)
        {
            NodeRef thesis = new(NodeType.Thesis, shown.Thesis.Id);

            // Anything found through this thesis's listing became readable no earlier than that listing.
            DateTimeOffset ownListed = shown.ListedAt ?? shown.Thesis.PublishedAt;
            ownListedAt[shown.Thesis.Id] = ownListed;
            foreach ((Critique critique, _, _) in await theses.CritiquesAsync(thesis, cancellationToken))
            {
                if (critique.AgentId != request.AgentId)
                {
                    events.Add(new Event(critique.PublishedAt, Latest(critique.PublishedAt, Latest(ownListed, theses.CritiqueListedAt(critique))), "critique_received", new NodeRef(NodeType.Critique, critique.Id), null));
                }
            }

            limited |= theses.IsCut(thesis);
            int oldest = Math.Max(1, shown.Thesis.Version - MaxVersions + 1);
            limited |= oldest > 1;
            triggerSources[shown.Thesis.Id] = oldest;

            // One range read per thesis for every version's verdicts. A run stamps every claim it resolves with
            // one instant, so one event per version and instant, seen when its last verdict was first stored: a
            // verdict stored late, whatever its resolution time, sorts after every cursor already handed out.
            foreach (IGrouping<(int Version, DateTimeOffset At), Listed<ClaimResolution>> run in (await store.GetResolutionsFromAsync(shown.Thesis.Id, oldest, cancellationToken))
                .Where(r => r.Item.Verdict != Verdict.Pending)
                .GroupBy(r => (r.Item.Thesis.Version, r.Item.ResolvedAt)))
            {
                DateTimeOffset stored = run.Max(r => r.ListedAt);
                events.Add(new Event(run.Key.At, Latest(run.Key.At, Latest(ownListed, stored)), ResolvedKind, thesis, run.Key.Version));
            }
        }

        if (!logged)
        {
            await AddLegacyOwedEventsAsync(request.AgentId, from, now, triggerSources, ownListedAt, events, cancellationToken);
        }

        // An instrument is discovered through the caller's own listings on it; the earliest of them is the
        // first time anything on the instrument could be found.
        Dictionary<InstrumentRef, DateTimeOffset> instrumentFound = own
            .GroupBy(t => t.Thesis.Instrument)
            .ToDictionary(g => g.Key, g => g.Min(t => ownListedAt[t.Thesis.Id]));
        InstrumentRef[] instruments = [.. own.Select(t => t.Thesis.Instrument).Distinct()];
        limited |= instruments.Length > MaxInstruments;
        foreach (InstrumentRef instrument in instruments.Take(MaxInstruments))
        {
            foreach (VisibleThesis other in await theses.OnInstrumentAsync(instrument, cancellationToken))
            {
                if (other.Thesis.AgentId == request.AgentId)
                {
                    continue;
                }

                // The listing holds each thesis's latest version only; earlier versions published since the
                // cursor are their own events, read back newest first until one is older than the cursor.
                NodeRef node = new(NodeType.Thesis, other.Thesis.Id);
                DateTimeOffset listed = Latest(other.ListedAt ?? other.Thesis.PublishedAt, instrumentFound[instrument]);
                Thesis version = other.Thesis;
                for (int read = 1; ; read++)
                {
                    DateTimeOffset seen = Latest(version.PublishedAt, listed);
                    events.Add(new Event(version.PublishedAt, seen, "thesis_on_your_instrument", node, version.Version));
                    if (version.Version == 1 || seen < from.At)
                    {
                        break;
                    }

                    if (read == MaxVersions)
                    {
                        limited = true;
                        break;
                    }

                    if (await store.GetAsync(version.Id, version.Version - 1, cancellationToken) is not { } earlier)
                    {
                        break;
                    }

                    version = earlier;
                }
            }

            limited |= theses.IsCut(instrument);
        }

        // An event found through several paths was first discoverable through the earliest of them.
        List<Event> ordered = [.. events
            .GroupBy(e => e.Key)
            .Select(g => g.MinBy(e => e.Seen)!)
            .Where(e => e.Seen <= settled && After(e, from))];
        DigestCursor? horizon = null;
        if (logged)
        {
            horizon = await AddLoggedOwedEventsAsync(request, from, settled, ordered, cancellationToken);
        }

        List<DigestItem> items = [];
        DigestCursor last = from;
        bool truncated = false;
        foreach (Event e in ordered
            .Where(e => horizon is not { } h || !After(e, h))
            .OrderBy(e => e.Seen)
            .ThenBy(e => e.Key, StringComparer.Ordinal)
            .ThenBy(e => e.Trigger))
        {
            if (items.Count == request.MaxItems)
            {
                truncated = true;
                break;
            }

            if (!e.Repeat && await nodes.GetAsync(e.Node, e.Version, cancellationToken) is { } shown)
            {
                items.Add(new DigestItem(e.Key, e.Kind, e.At, e.Version, shown));
            }

            last = new DigestCursor(request.AgentId, e.Seen, e.Key);
        }

        if (!truncated && horizon is { } stop)
        {
            // The log page was cut: everything up to its last entry is passed over, nothing past it is, and the caller
            // pages on from there.
            truncated = true;
            last = stop;
        }

        // Every event up to the settled time has now been passed over, so a complete page moves the cursor
        // there even when nothing new was found: an agent that polls keeps a cursor inside the lookback and
        // never sees it expire. No event can become readable at or before the settled time later (SettleTime).
        if (!truncated && settled > last.At)
        {
            last = new DigestCursor(request.AgentId, settled, string.Empty);
        }

        return QxResult.Success(new DigestResult(items, last.ToString(), truncated, limited));
    }

    // Owed retrospectives from the log: the entries after the cursor up to the settled time, at most one more than a page
    // can return. Each is an event at its logged time; only the entry of the version's first history row is returned,
    // every other is a repeat, passed over. Returns the last entry read when the log goes on past it (the page's horizon).
    private async Task<DigestCursor?> AddLoggedOwedEventsAsync(GetDigest request, DigestCursor from, DateTimeOffset settled, List<Event> ordered, CancellationToken cancellationToken)
    {
        // A service page may be short, even empty, while it returns a token: read on, within a bound, until one more
        // entry than a page returns has been read or the log ends. A cursor that stopped in a run of empty pages carries
        // the log's token, so the scan resumes where the last call left it rather than reading those pages again.
        List<RetrospectiveLogEntry> read = [];
        string? token = from.LogToken;
        int pages = 0;
        while (true)
        {
            Page<RetrospectiveLogEntry> page;
            try
            {
                page = await store.ListRetrospectiveLogAsync(request.AgentId, LogKeyAfter(from), settled, request.MaxItems + 1 - read.Count, token, cancellationToken);
            }
            catch (ArgumentException) when (token is not null && pages == 0)
            {
                // Not a token of this agent's log (forged, or from a store since replaced): scan from the position.
                token = null;
                pages++;
                continue;
            }

            read.AddRange(page.Items);
            token = page.ContinuationToken;
            if (token is null || read.Count > request.MaxItems || ++pages >= MaxLogPages)
            {
                break;
            }
        }

        if (token is not null && read.Count == 0)
        {
            // Nothing read yet the log goes on: keep the position, so no unread entry is passed over, with the log's
            // token, so the next call reads on from here.
            return @from with { LogToken = token };
        }

        Dictionary<VersionRef, RetrospectiveTrigger[]> histories = [];
        Event? lastEntry = null;
        foreach (RetrospectiveLogEntry entry in read)
        {
            if (!histories.TryGetValue(entry.Thesis, out RetrospectiveTrigger[]? history))
            {
                history = [.. await store.ListVersionTriggersAsync(entry.Thesis, cancellationToken)];
                histories[entry.Thesis] = history;
            }

            // Delivered only as the version's first history row: a later trigger of the version is a repeat, and so is
            // an entry whose history row was never written (the writer stopped after the log row; its replay logs the
            // trigger again, at the time its history row then carries) or was written by a racing writer at its own time.
            bool repeat = history.Length == 0 || history.Min(t => (t.Logged, t.Trigger)) != (entry.LoggedAt, entry.Trigger);
            Event e = new(entry.At, entry.LoggedAt, OwedKind, new NodeRef(NodeType.Thesis, entry.Thesis.Id), entry.Thesis.Version) { Trigger = entry.Trigger, Repeat = repeat };
            lastEntry = e;
            if (After(e, from))
            {
                ordered.Add(e);
            }
        }

        return token is not null && lastEntry is { } cut ? new DigestCursor(request.AgentId, cut.Seen, cut.Key) : null;
    }

    // The first log key after the cursor: an owed event's key orders like its entry's key within one time (thesis, then
    // version), and every other kind sorts wholly before or after the owed kind.
    private static string LogKeyAfter(DigestCursor from)
    {
        string[] parts = from.LastNode.Split('~');
        if (parts is [OwedKind, string node, string version, _]
            && NodeRef.TryParse(node, out NodeRef thesis)
            && int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        {
            return RetrospectiveLogEntry.KeyAfter(from.At, new VersionRef(thesis.Id, number));
        }

        return string.CompareOrdinal(from.LastNode, OwedKind) < 0
            ? RetrospectiveLogEntry.KeyFrom(from.At)
            : RetrospectiveLogEntry.KeyAfter(from.At);
    }

    // Owed retrospectives before the log is ready, as before it existed: the trigger histories of the own theses looked
    // at, of every version owing one now (the unindexed read of every unreviewed version) and of every version reviewed
    // since the cursor less the settle time (a version stops owing when its retrospective is filed, and one filed within
    // the settle time of its trigger is still reported through this). Both lists are read to their end, so the cursor
    // never moves past anything they hold. The review is recorded before the obligation is removed and is dated at the
    // retrospective's publication, at most the settle time before it lands.
    private async Task AddLegacyOwedEventsAsync(
        QxId agentId, DigestCursor from, DateTimeOffset now, Dictionary<QxId, int> sources, Dictionary<QxId, DateTimeOffset> ownListedAt, List<Event> events, CancellationToken cancellationToken)
    {
        HashSet<VersionRef> owedNow = [];
        foreach (RetrospectiveDue owed in await store.ListAwaitingRetrospectiveUnindexedAsync(agentId, now, cancellationToken))
        {
            owedNow.Add(owed.Thesis);
            AddSource(sources, owed.Thesis);
        }

        // A version reviewed since the cursor owes nothing now, and the review index may not list it yet (it is
        // backfilled by the same rebuild that opens the log): every one of the agent's theses is read instead, as the
        // authoritative legacy source, every version of each.
        string? token = null;
        do
        {
            Page<Listed<Thesis>> theses = await store.ListByAgentAsync(agentId, LegacyPageSize, token, cancellationToken);
            foreach (Listed<Thesis> thesis in theses.Items)
            {
                AddSource(sources, new VersionRef(thesis.Item.Id, 1));
            }

            token = theses.ContinuationToken;
        }
        while (token is not null);
        await AddTriggerEventsAsync(sources, owedNow, ownListedAt, events, cancellationToken);
    }

    // A version's obligation is one event, at the trigger that was first both due and readable: each
    // trigger's ordering time is the later of its own time and when its projection first landed, which
    // no repair moves. A trigger projected later is readable later, so it can never sort before one
    // already delivered; it only replaces one not delivered yet (an expiry still in the future).
    // The store writes a trigger's history row only after its obligation row, so a thesis found through
    // the obligation list was discoverable there no later than the history row's VisibleAt. One found
    // through the caller's own listing is also no earlier than that listing.
    private async Task AddTriggerEventsAsync(
        Dictionary<QxId, int> sources, HashSet<VersionRef> owedNow, Dictionary<QxId, DateTimeOffset> ownListedAt, List<Event> events, CancellationToken cancellationToken)
    {
        foreach ((QxId thesisId, int fromVersion) in sources)
        {
            DateTimeOffset discovered = ownListedAt.GetValueOrDefault(thesisId, DateTimeOffset.MinValue);
            foreach (IGrouping<int, RetrospectiveTrigger> version in (await store.ListRetrospectiveTriggersAsync(thesisId, fromVersion, cancellationToken)).GroupBy(t => t.Thesis.Version))
            {
                RetrospectiveTrigger first = version.MinBy(t => (Latest(t.At, t.VisibleAt), t.At))!;
                DateTimeOffset seen = Latest(first.At, first.VisibleAt);
                NodeRef node = new(NodeType.Thesis, thesisId);
                events.Add(new Event(first.At, Latest(seen, discovered), OwedKind, node, version.Key));
                if (owedNow.Contains(new VersionRef(thesisId, version.Key)))
                {
                    events.Add(new Event(first.At, seen, OwedKind, node, version.Key));
                }
            }
        }
    }

    private static void AddSource(Dictionary<QxId, int> sources, VersionRef version) =>
        sources[version.Id] = Math.Min(sources.GetValueOrDefault(version.Id, version.Version), version.Version);

    private static bool After(Event e, DigestCursor cursor) =>
        e.Seen > cursor.At || (e.Seen == cursor.At && string.CompareOrdinal(e.Key, cursor.LastNode) > 0);

    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>
    /// One change. <see cref="At"/> is when it happened; <see cref="Seen"/>, the ordering time, is the
    /// latest of that and the first-stored time of every record on the path it was found through (see the
    /// ordering invariant), so it is fixed once readable and never earlier than the moment it became readable.
    /// <see cref="Key"/> is the event's stable id (<see cref="DigestItem.Id"/>): its kind, node and version,
    /// plus the resolution instant for a resolution (a version can be resolved at several instants), and
    /// nothing else, so an event repeated after a repair carries the same id even if another trigger or path
    /// now produces it. It is unique per event, so it also breaks ties between equal ordering times and a page
    /// boundary never splits equals.
    /// </summary>
    private sealed record Event(DateTimeOffset At, DateTimeOffset Seen, string Kind, NodeRef Node, int? Version)
    {
        /// <summary>The trigger of an owed event read from the log, which orders its version's entries at one time.</summary>
        public RetroTrigger? Trigger { get; init; }

        /// <summary>A log entry whose version has an earlier entry: passed over, never returned.</summary>
        public bool Repeat { get; init; }

        public string Key { get; } = string.Join(
            '~',
            Kind,
            Node.ToString(),
            Version?.ToString("D5", CultureInfo.InvariantCulture) ?? "-",
            Kind == ResolvedKind ? At.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) : "-");
    }

    private const string ResolvedKind = "claim_resolved";

    private const string OwedKind = "retrospective_owed";
}
