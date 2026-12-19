// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// What changed for the agent, oldest first: critiques of its theses by others, verdicts on its claims
/// (on every version, one event per version and resolution instant), retrospectives it came to owe, and
/// new theses or versions by others on instruments it has written about (every version published since the
/// cursor, not only the latest, up to <see cref="MaxVersions"/> per thesis). A versioned event's node is
/// that version.
/// <para>
/// Events are ordered by their own time, and an event can become listable some time after that time (an
/// accepted write reaches its listings up to <see cref="SettleTime"/> later, after a crash and replay). The
/// digest therefore lists only events at least <see cref="SettleTime"/> old, so that nothing listed later
/// can sort before a cursor already returned: every event is delivered once, a few minutes late.
/// Resolutions carry the resolver's <c>asOf</c>, so the resolution worker must record them within the
/// same time.
/// </para>
/// <para>
/// The cursor is the last item returned; without one (or with one older than <see cref="GetDigest.MaxLookback"/>)
/// the digest starts that far back. Its sources are bounded (<see cref="MaxOwnTheses"/>,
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

    /// <summary>How old an event must be before it is listed: an accepted write's home-write deadline plus the queue's invisibility.</summary>
    public static readonly TimeSpan SettleTime = WriteCommitter.HomeWriteDeadline + WriteCommitter.AcceptedInvisibility;

    public async Task<QxResult<DigestResult>> HandleAsync(GetDigest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.MaxItems is < 1 or > GetDigest.MaxMaxItems)
        {
            return QxResult.Failure<DigestResult>(QxError.Invalid("max_items", $"Use 1 to {GetDigest.MaxMaxItems}."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        DigestCursor from = new(request.AgentId, now - GetDigest.MaxLookback, string.Empty);
        if (request.Since is not null)
        {
            if (!DigestCursor.TryParse(request.Since, request.AgentId, out DigestCursor given))
            {
                return QxResult.Failure<DigestResult>(QxError.Invalid("since", "Pass the cursor from your last qx_digest unchanged, or omit since to start from the last week."));
            }

            if (given.At > from.At)
            {
                from = given;
            }
        }

        List<Event> events = [];
        IReadOnlyList<VisibleThesis> mine = await theses.ByAgentAsync(request.AgentId, cancellationToken);
        bool limited = theses.IsCut(request.AgentId) || mine.Count > MaxOwnTheses;
        IReadOnlyList<VisibleThesis> own = [.. mine.Take(MaxOwnTheses)];
        foreach (VisibleThesis shown in own)
        {
            NodeRef thesis = new(NodeType.Thesis, shown.Thesis.Id);
            foreach ((Critique critique, _, _) in await theses.CritiquesAsync(thesis, cancellationToken))
            {
                if (critique.AgentId != request.AgentId)
                {
                    events.Add(new Event(critique.PublishedAt, "critique_received", new NodeRef(NodeType.Critique, critique.Id), null));
                }
            }

            limited |= theses.IsCut(thesis);
            int oldest = Math.Max(1, shown.Thesis.Version - MaxVersions + 1);
            limited |= oldest > 1;
            for (int version = shown.Thesis.Version; version >= oldest; version--)
            {
                // A run stamps every claim it resolves with one instant, so one event per version and instant.
                foreach ((int resolved, DateTimeOffset at) in (await theses.ResolutionsAsync(new VersionRef(shown.Thesis.Id, version), cancellationToken))
                    .Where(r => r.Verdict != Verdict.Pending)
                    .Select(r => (r.Thesis.Version, r.ResolvedAt))
                    .Distinct())
                {
                    events.Add(new Event(at, "claim_resolved", thesis, resolved));
                }
            }
        }

        foreach (RetrospectiveDue owed in await store.ListAwaitingRetrospectiveAsync(request.AgentId, now, cancellationToken))
        {
            events.Add(new Event(owed.OwedSince, "retrospective_owed", new NodeRef(NodeType.Thesis, owed.Thesis.Id), owed.Thesis.Version));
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
                Thesis version = other.Thesis;
                for (int read = 1; ; read++)
                {
                    events.Add(new Event(version.PublishedAt, "thesis_on_your_instrument", node, version.Version));
                    if (version.Version == 1 || version.PublishedAt < from.At)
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
            .DistinctBy(e => (e.At, e.Key))
            .Where(e => e.At <= settled && After(e, from))
            .OrderBy(e => e.At)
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

            last = new DigestCursor(request.AgentId, e.At, e.Key);
        }

        return QxResult.Success(new DigestResult(items, last.ToString(), truncated, limited));
    }

    private static bool After(Event e, DigestCursor cursor) =>
        e.At > cursor.At || (e.At == cursor.At && string.CompareOrdinal(e.Key, cursor.LastNode) > 0);

    /// <summary>One change. Its key is unique per node, kind and version, so a page boundary never splits equals.</summary>
    private sealed record Event(DateTimeOffset At, string Kind, NodeRef Node, int? Version)
    {
        public string Key { get; } = $"{Node}~{Kind}~{Version?.ToString("D5", CultureInfo.InvariantCulture) ?? "-"}";
    }
}
