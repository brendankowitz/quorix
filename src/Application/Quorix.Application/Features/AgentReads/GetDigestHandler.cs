// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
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
/// </summary>
public sealed class GetDigestHandler(PublicTheses theses, AgentNodes nodes, IThesisStore store, TimeProvider timeProvider)
    : IRequestHandler<GetDigest, QxResult<DigestResult>>
{
    /// <summary>Most of the agent's own theses looked at, most recent first.</summary>
    public const int MaxOwnTheses = 50;

    /// <summary>Most instruments whose new theses are looked at.</summary>
    public const int MaxInstruments = 10;

    /// <summary>Most versions per own thesis whose resolutions are looked at, newest first.</summary>
    public const int MaxVersions = 20;

    /// <summary>Most versions owing a retrospective, and most reviewed since the cursor, whose triggers are looked at.</summary>
    public const int MaxOwedSources = 50;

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

        // Retrospectives owed come from the durable trigger history, which keeps a trigger after the
        // retrospective is filed. The history of every own thesis looked at is read, of any older thesis that owes
        // one now (that read also writes any history an obligation projected before the history existed is missing,
        // visible from then on), and of any version reviewed since the cursor less the settle time: a version stops
        // owing when its retrospective is filed, and one filed within the settle time of its trigger is still reported
        // through this, whichever thesis it is on. The review is recorded before the obligation is removed and is
        // dated at the retrospective's publication, at most the settle time before it lands.
        HashSet<VersionRef> owedNow = [];
        (IReadOnlyList<RetrospectiveDue> owing, bool moreOwing) = await OwedRetrospectives.ReadAsync(store, request.AgentId, now, MaxOwedSources, null, cancellationToken);
        limited |= moreOwing;
        foreach (RetrospectiveDue owed in owing)
        {
            owedNow.Add(owed.Thesis);
            AddSource(triggerSources, owed.Thesis);
        }

        Page<RetrospectiveReview> reviewed = await store.ListReviewedSinceAsync(request.AgentId, from.At - SettleTime, MaxOwedSources, null, cancellationToken);
        limited |= reviewed.ContinuationToken is not null;
        foreach (RetrospectiveReview review in reviewed.Items)
        {
            AddSource(triggerSources, review.Thesis);
        }

        foreach ((QxId thesisId, int fromVersion) in triggerSources)
        {
            // A version's obligation is one event, at the trigger that was first both due and readable: each
            // trigger's ordering time is the later of its own time and when its projection first landed, which
            // no repair moves. A trigger projected later is readable later, so it can never sort before one
            // already delivered; it only replaces one not delivered yet (an expiry still in the future).
            // The store writes a trigger's history row only after its obligation row, so a thesis found through
            // the obligation list was discoverable there no later than the history row's VisibleAt. One found
            // through the caller's own listing is also no earlier than that listing.
            DateTimeOffset discovered = ownListedAt.GetValueOrDefault(thesisId, DateTimeOffset.MinValue);
            foreach (IGrouping<int, RetrospectiveTrigger> version in (await store.ListRetrospectiveTriggersAsync(thesisId, fromVersion, cancellationToken)).GroupBy(t => t.Thesis.Version))
            {
                RetrospectiveTrigger first = version.MinBy(t => (Latest(t.At, t.VisibleAt), t.At))!;
                DateTimeOffset seen = Latest(first.At, first.VisibleAt);
                NodeRef node = new(NodeType.Thesis, thesisId);
                events.Add(new Event(first.At, Latest(seen, discovered), "retrospective_owed", node, version.Key));
                if (owedNow.Contains(new VersionRef(thesisId, version.Key)))
                {
                    events.Add(new Event(first.At, seen, "retrospective_owed", node, version.Key));
                }
            }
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

        DateTimeOffset settled = now - SettleTime;
        List<DigestItem> items = [];
        DigestCursor last = from;
        bool truncated = false;
        // An event found through several paths was first discoverable through the earliest of them.
        foreach (Event e in events
            .GroupBy(e => e.Key)
            .Select(g => g.MinBy(e => e.Seen)!)
            .Where(e => e.Seen <= settled && After(e, from))
            .OrderBy(e => e.Seen)
            .ThenBy(e => e.Key, StringComparer.Ordinal))
        {
            if (items.Count == request.MaxItems)
            {
                truncated = true;
                break;
            }

            if (await nodes.GetAsync(e.Node, e.Version, cancellationToken) is { } shown)
            {
                items.Add(new DigestItem(e.Key, e.Kind, e.At, e.Version, shown));
            }

            last = new DigestCursor(request.AgentId, e.Seen, e.Key);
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
        public string Key { get; } = string.Join(
            '~',
            Kind,
            Node.ToString(),
            Version?.ToString("D5", CultureInfo.InvariantCulture) ?? "-",
            Kind == ResolvedKind ? At.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) : "-");
    }

    private const string ResolvedKind = "claim_resolved";
}
