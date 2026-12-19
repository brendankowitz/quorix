// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Quorix.Application.Features.ReplayAcceptedWrite;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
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
/// Events are ordered by ingestion, not by their own time: an event's ordering time is the latest of its
/// own time and the first-listed time (<see cref="Listed{T}.ListedAt"/>) of every listing it was found
/// through. A listing repaired late by a replay, at any age, therefore sorts after every cursor already
/// returned, and since a repair keeps an existing entry's time a second repair does not deliver it again.
/// <see cref="SettleTime"/> now bounds only writes in flight: a version or resolution whose home write
/// lands up to that long after its own time, plus clock skew between the store and this host. It is the
/// replay's abandon time, the point after which the platform treats an accepted write that has not landed
/// as never landing, so no accepted write can become readable behind a cursor already returned. Resolutions
/// carry the resolver's <c>asOf</c>, so the resolution worker must record them within the same time.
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
        IReadOnlyList<VisibleThesis> mine = await theses.ByAgentAsync(request.AgentId, cancellationToken);
        bool limited = theses.IsCut(request.AgentId) || mine.Count > MaxOwnTheses;
        IReadOnlyList<VisibleThesis> own = [.. mine.Take(MaxOwnTheses)];
        foreach (VisibleThesis shown in own)
        {
            NodeRef thesis = new(NodeType.Thesis, shown.Thesis.Id);

            // Anything found through this thesis's listing became readable no earlier than that listing.
            DateTimeOffset ownListed = shown.ListedAt ?? shown.Thesis.PublishedAt;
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
            // one instant, so one event per version and instant.
            foreach ((int resolved, DateTimeOffset at) in (await store.GetResolutionsFromAsync(shown.Thesis.Id, oldest, cancellationToken))
                .Where(r => r.Verdict != Verdict.Pending)
                .Select(r => (r.Thesis.Version, r.ResolvedAt))
                .Distinct())
            {
                events.Add(new Event(at, Latest(at, ownListed), "claim_resolved", thesis, resolved));
            }
        }

        // Retrospectives owed come from the durable trigger history, which keeps a trigger after the
        // retrospective is filed, so one filed within the settle time is still reported. The history of every
        // own thesis looked at is read, and of any older thesis that owes one now (that read also writes any
        // history an obligation projected before the history existed is missing, visible from then on).
        foreach (RetrospectiveDue owed in await store.ListAwaitingRetrospectiveAsync(request.AgentId, now, cancellationToken))
        {
            triggerSources[owed.Thesis.Id] = Math.Min(triggerSources.GetValueOrDefault(owed.Thesis.Id, owed.Thesis.Version), owed.Thesis.Version);
        }

        foreach ((QxId thesisId, int fromVersion) in triggerSources)
        {
            // A version's obligation is one event, at the trigger that was first both due and readable: each
            // trigger's ordering time is the later of its own time and when its projection first landed, which
            // no repair moves. A trigger projected later is readable later, so it can never sort before one
            // already delivered; it only replaces one not delivered yet (an expiry still in the future).
            foreach (IGrouping<int, RetrospectiveTrigger> version in (await store.ListRetrospectiveTriggersAsync(thesisId, fromVersion, cancellationToken)).GroupBy(t => t.Thesis.Version))
            {
                RetrospectiveTrigger first = version.MinBy(t => (Latest(t.At, t.VisibleAt), t.At))!;
                events.Add(new Event(first.At, Latest(first.At, first.VisibleAt), "retrospective_owed", new NodeRef(NodeType.Thesis, thesisId), version.Key));
            }
        }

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
                DateTimeOffset listed = other.ListedAt ?? other.Thesis.PublishedAt;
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
        foreach (Event e in events
            .DistinctBy(e => (e.Seen, e.Key))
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
                items.Add(new DigestItem(e.Kind, e.At, e.Version, shown));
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

    private static bool After(Event e, DigestCursor cursor) =>
        e.Seen > cursor.At || (e.Seen == cursor.At && string.CompareOrdinal(e.Key, cursor.LastNode) > 0);

    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>
    /// One change. <see cref="At"/> is when it happened; <see cref="Seen"/>, the ordering time, is the
    /// latest of that and the first-listed time of every listing it was found through, so it is fixed once
    /// readable and never earlier than the moment it became readable. Its key is unique per node, kind,
    /// version and own time, so two events that share an ordering time (resolutions at different instants
    /// found through one late-repaired listing) stay distinct, and a page boundary never splits equals.
    /// </summary>
    private sealed record Event(DateTimeOffset At, DateTimeOffset Seen, string Kind, NodeRef Node, int? Version)
    {
        public string Key { get; } = $"{Node}~{Kind}~{Version?.ToString("D5", CultureInfo.InvariantCulture) ?? "-"}~{At.UtcTicks.ToString("D19", CultureInfo.InvariantCulture)}";
    }
}
