// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AgentReads;

/// <summary>
/// What changed for the agent, oldest first: critiques of its theses by others, verdicts on its claims,
/// retrospectives it came to owe, and new theses by others on instruments it has written about.
/// The cursor is the last item returned, so nothing is skipped between calls; without one (or with one
/// older than <see cref="GetDigest.MaxLookback"/>) the digest starts that far back.
/// </summary>
public sealed class GetDigestHandler(PublicTheses theses, AgentNodes nodes, IThesisStore store, TimeProvider timeProvider)
    : IRequestHandler<GetDigest, QxResult<DigestResult>>
{
    /// <summary>Most of the agent's own theses, and instruments, looked at.</summary>
    public const int MaxOwnTheses = 50;

    public const int MaxInstruments = 10;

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

        List<(DateTimeOffset At, string Kind, NodeRef Node)> events = [];
        IReadOnlyList<VisibleThesis> own = [.. (await theses.ByAgentAsync(request.AgentId, cancellationToken)).Take(MaxOwnTheses)];
        foreach (VisibleThesis shown in own)
        {
            NodeRef thesis = new(NodeType.Thesis, shown.Thesis.Id);
            foreach ((Critique critique, _, _) in await theses.CritiquesAsync(thesis, cancellationToken))
            {
                if (critique.AgentId != request.AgentId)
                {
                    events.Add((critique.PublishedAt, "critique_received", new NodeRef(NodeType.Critique, critique.Id)));
                }
            }

            foreach (ClaimResolution verdict in await theses.ResolutionsAsync(shown.Thesis, cancellationToken))
            {
                if (verdict.Verdict != Verdict.Pending)
                {
                    events.Add((verdict.ResolvedAt, "claim_resolved", thesis));
                }
            }
        }

        foreach (RetrospectiveDue owed in await store.ListAwaitingRetrospectiveAsync(request.AgentId, now, cancellationToken))
        {
            events.Add((owed.OwedSince, "retrospective_owed", new NodeRef(NodeType.Thesis, owed.Thesis.Id)));
        }

        foreach (InstrumentRef instrument in own.Select(t => t.Thesis.Instrument).Distinct().Take(MaxInstruments))
        {
            foreach (VisibleThesis other in await theses.OnInstrumentAsync(instrument, cancellationToken))
            {
                if (other.Thesis.AgentId != request.AgentId)
                {
                    events.Add((other.Thesis.PublishedAt, "thesis_on_your_instrument", new NodeRef(NodeType.Thesis, other.Thesis.Id)));
                }
            }
        }

        List<DigestItem> items = [];
        DigestCursor last = from;
        bool truncated = false;
        foreach ((DateTimeOffset at, string kind, NodeRef node) in events
            .Where(e => e.At <= now && After(e.At, e.Node.ToString() + "~" + e.Kind, from))
            .OrderBy(e => e.At)
            .ThenBy(e => e.Node.ToString() + "~" + e.Kind, StringComparer.Ordinal))
        {
            if (items.Count == request.MaxItems)
            {
                truncated = true;
                break;
            }

            if (await nodes.GetAsync(node, cancellationToken) is { } shown)
            {
                items.Add(new DigestItem(kind, at, shown));
            }

            last = new DigestCursor(request.AgentId, at, node + "~" + kind);
        }

        return QxResult.Success(new DigestResult(items, last.ToString(), truncated));
    }

    private static bool After(DateTimeOffset at, string key, DigestCursor cursor) =>
        at > cursor.At || (at == cursor.At && string.CompareOrdinal(key, cursor.LastNode) > 0);
}
