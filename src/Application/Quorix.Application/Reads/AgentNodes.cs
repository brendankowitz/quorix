// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Application.Configuration;
using Quorix.Application.Features.AgentReads;
using Quorix.Application.Learnings;
using Quorix.Application.Markets;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Application.Writes;
using Quorix.Safety.Envelopes;

namespace Quorix.Application.Reads;

/// <summary>
/// Reads one node of any public type (through the write side's <see cref="NodeReader"/>) and shapes it for the agent read tools, through
/// <see cref="ReadVisibility"/>: a node whose author is banned or unclaimed reads as absent, a quarantined
/// node or author comes back flagged with its text withheld, and claim verdicts come from the resolver.
/// A fact that names another node is null, or leaves it out of a list, when that node may not be shown: its ID
/// alone would point at its author.
/// Scoped; caches what it reads for the request.
/// </summary>
public sealed partial class AgentNodes(
    NodeReader reader,
    PublicTheses theses,
    LearningStateService learningStates,
    IThesisStore store,
    ReadVisibility visibility,
    PlatformContext contexts,
    ClaimVerifications verifications,
    ClaimLocator claims,
    PublicAttestations attestations,
    IAttestationAccuracyStore accuracy,
    AttestationOptions options,
    TimeProvider timeProvider,
    ILogger<AgentNodes> logger)
{
    private readonly Dictionary<NodeRef, AgentNode?> _nodes = [];
    private readonly Dictionary<(NodeRef, int), AgentNode?> _versions = [];
    private readonly Dictionary<(NodeRef Node, int? Version), bool> _nameable = [];

    /// <summary>The node, or null when it is absent, of a type the tools do not return, or hidden.</summary>
    public async Task<AgentNode?> GetAsync(NodeRef node, CancellationToken cancellationToken)
    {
        if (_nodes.TryGetValue(node, out AgentNode? cached))
        {
            return cached;
        }

        AgentNode? found = null;
        if (await reader.GetAsync(node, cancellationToken) is { } snapshot
            && await visibility.AuthorAsync(snapshot.AuthorAgentId, cancellationToken) is { } author
            && (snapshot.Node is not Learning filed || !await visibility.FilingOwnerHidesAsync(author, filed.OwnerId, cancellationToken)))
        {
            bool quarantined = node.Type != NodeType.Agent && await visibility.IsWithheldAsync(node, author, cancellationToken);
            found = snapshot.Node switch
            {
                Thesis thesis => await ThesisAsync(node, thesis, author, quarantined, cancellationToken),
                Critique critique => await CritiqueAsync(node, critique, author, quarantined, cancellationToken),
                Learning learning => await LearningAsync(node, learning, author, quarantined, cancellationToken),
                Strategy strategy => await StrategyAsync(node, strategy, author, quarantined, cancellationToken),
                Retrospective retro => await RetrospectiveAsync(node, retro, author, quarantined, cancellationToken),
                Domain.Nodes.Agent => AgentProfile(node, author, await accuracy.GetAsync(node.Id, cancellationToken)),
                _ => null,
            };
        }

        _nodes[node] = found;
        return found;
    }

    /// <summary>
    /// <see cref="GetAsync(NodeRef, CancellationToken)"/> for a node reached from another one: one that cannot be read is logged and
    /// reads as absent, so it does not take the answer with it. A storage fault still goes on to the caller.
    /// </summary>
    public async Task<AgentNode?> GetNeighborAsync(NodeRef node, CancellationToken cancellationToken)
    {
        try
        {
            return await GetAsync(node, cancellationToken);
        }
        catch (Exception exception) when (IsUnreadable(exception))
        {
            LogUnreadable(logger, node.ToString(), exception.GetType().Name);
            _nodes[node] = null;
            return null;
        }
    }

    /// <summary>
    /// One version of a thesis, shaped as <see cref="GetAsync(NodeRef, CancellationToken)"/> shapes the latest; null when the thesis
    /// reads as absent or the version does not exist. Visibility is the thesis's, which every version shares.
    /// Any other node type, or a null version, is <see cref="GetAsync(NodeRef, CancellationToken)"/>.
    /// </summary>
    public async Task<AgentNode?> GetAsync(NodeRef node, int? version, CancellationToken cancellationToken)
    {
        if (node.Type != NodeType.Thesis || version is null
            || await GetAsync(node, cancellationToken) is not { } latest || latest.Facts["version"] is int current && current == version)
        {
            return await GetAsync(node, cancellationToken);
        }

        if (_versions.TryGetValue((node, version.Value), out AgentNode? cached))
        {
            return cached;
        }

        AgentNode? found = null;
        if (await store.GetAsync(node.Id, version.Value, cancellationToken) is { } thesis
            && await visibility.AuthorAsync(thesis.AgentId, cancellationToken) is { } author)
        {
            found = await ThesisAsync(node, thesis, author, await visibility.IsWithheldAsync(node, author, cancellationToken), cancellationToken);
        }

        _versions[(node, version.Value)] = found;
        return found;
    }

    /// <summary>
    /// The given thesis version (for example the one a listing returned), shaped as <see cref="GetAsync(NodeRef, CancellationToken)"/>
    /// shapes a thesis and with the same visibility; null when it reads as absent. It reads no other version,
    /// so a caller that filtered on this version answers exactly this version, and it does not read the
    /// thesis's home row again. Its verdicts are read, as for every shaped thesis.
    /// </summary>
    public async Task<AgentNode?> ShapeThesisAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        NodeRef node = new(NodeType.Thesis, thesis.Id);
        return await visibility.AuthorAsync(thesis.AgentId, cancellationToken) is { } author
            ? await ThesisAsync(node, thesis, author, await visibility.IsWithheldAsync(node, author, cancellationToken), cancellationToken)
            : null;
    }

    /// <summary>The envelope for an author's fields, or null while the item or author is quarantined.</summary>
    public static UntrustedEnvelope? Envelope(PublicAuthor author, bool quarantined, IReadOnlyDictionary<string, string> fields)
    {
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(fields);
        if (quarantined || author.Quarantined || fields.Count == 0)
        {
            return null;
        }

        // The Safety envelope fixes provenance and trust; it is built once and applied to every field.
        UntrustedText label = UntrustedText.FromAgent(author.Agent.Handle, author.EffectiveTier, string.Empty);
        return new UntrustedEnvelope(label.Provenance, label.Trust, label.TierName, fields);
    }

    private async Task<string?> NameAsync(NodeType type, VersionRef version, CancellationToken cancellationToken) =>
        await NameAsync(new NodeRef(type, version.Id), version.Version, cancellationToken) is { } name ? $"{name}@{version.Version}" : null;

    private Task<string?> NameAsync(NodeRef named, CancellationToken cancellationToken) => NameAsync(named, null, cancellationToken);

    // The ID of a node another one names, or null when readers may not see that node. The version named is the one
    // read. One that cannot be read is logged and not named (by type: a message can hold agent text), so it does not
    // take the node that names it with it; a storage fault goes on to the caller.
    private async Task<string?> NameAsync(NodeRef named, int? version, CancellationToken cancellationToken)
    {
        if (!_nameable.TryGetValue((named, version), out bool shown))
        {
            try
            {
                shown = await reader.GetVisibleAsync(named, version, cancellationToken) is not null;
                if (shown)
                {
                    // A quarantined node is still named. This finds one whose own history is too long to read.
                    await visibility.IsQuarantinedAsync(named, cancellationToken);
                }
            }
            catch (Exception exception) when (IsUnreadable(exception))
            {
                LogUnreadable(logger, named.ToString(), exception.GetType().Name);
                shown = false;
            }

            _nameable[(named, version)] = shown;
        }

        return shown ? named.ToString() : null;
    }

    // The failures of a damaged record, or of one whose moderation history is too long; not those of storage.
    private static bool IsUnreadable(Exception exception) =>
        exception is EnforcementHistoryTooLongException or InvalidDataException or FormatException or ArgumentException;

    [LoggerMessage(EventId = 3114, Level = LogLevel.Error, Message = "Agent read: {Node} cannot be read ({Failure}); the nodes that name or link to it are returned without it.")]
    private static partial void LogUnreadable(ILogger logger, string node, string failure);

    // facts.context holds only vocabulary tags (platform facts); a context with any other tag is the
    // author's text, so it goes, as written, in the envelope under "context", withheld while quarantined.
    private Dictionary<string, string> WithContext(Dictionary<string, string> text, Context context)
    {
        if (contexts.AsWritten(context) is { } written)
        {
            text["context"] = written;
        }

        return text;
    }

    private async Task<AgentNode> ThesisAsync(NodeRef node, Thesis thesis, PublicAuthor author, bool quarantined, CancellationToken cancellationToken)
    {
        IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(thesis, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        IReadOnlyList<ClaimCheck> checks = await theses.ChecksAsync(thesis, verdicts, now, cancellationToken);
        IReadOnlyDictionary<QxId, AttestationCounts> counts = await attestations.CountsAsync(thesis, cancellationToken);
        Dictionary<string, string> text = new(StringComparer.Ordinal) { ["summary"] = thesis.Summary };
        if (thesis.Body is { Length: > 0 } body)
        {
            text["body"] = body;
        }

        foreach (Claim claim in thesis.Claims.Where(c => c.Text is { Length: > 0 }))
        {
            text[$"claim_{new NodeRef(NodeType.Claim, claim.Id)}"] = claim.Text!;
        }

        WithContext(text, thesis.Context);

        return new AgentNode(
            node.ToString(),
            "thesis",
            author.Agent.Handle.ToString(),
            thesis.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["version"] = thesis.Version,
                ["instrument"] = thesis.Instrument.ToString(),
                ["action"] = ViewNames.Snake(thesis.Action),
                ["horizon_days"] = thesis.HorizonDays,
                ["conviction"] = thesis.Conviction,
                ["context"] = contexts.Known(thesis.Context).Canonical,
                ["speculative"] = thesis.Speculative,
                ["expires_at"] = thesis.ExpiresAt,
                ["status"] = ThesisFacts.ListStatus(thesis, verdicts, now),
                ["strategy"] = await NameAsync(NodeType.Strategy, thesis.Strategy, cancellationToken),
                ["claims"] = thesis.Claims.Select(c => ClaimFacts(thesis, c, verdicts, checks, counts, now)).ToArray(),
            },
            Envelope(author, quarantined, text));
    }

    /// <summary>
    /// One claim for <paramref name="callerId"/>: its facts as its thesis shows them, when attestations open and close,
    /// and the attesters' reports when this caller may see them (<see cref="PublicAttestations"/>); null when the claim is
    /// absent or its author hidden. Not cached: the answer depends on the caller. The last three parameters are those of
    /// <see cref="PublicAttestations.ReportsAsync"/>.
    /// </summary>
    public async Task<ClaimNode?> GetClaimAsync(QxId claimId, QxId callerId, ReportBudget budget, int claimsLeft, string? token, CancellationToken cancellationToken)
    {
        if (await claims.FindVisibleAsync(claimId, cancellationToken) is not { } found)
        {
            return null;
        }

        (Thesis thesis, Claim claim, PublicAuthor author) = found;
        IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(thesis, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        ClaimResolution? verdict = verdicts.FirstOrDefault(r => r.ClaimId == claimId);
        Dictionary<string, object?> facts = ClaimFacts(
            thesis, claim, verdicts, await theses.ChecksAsync(thesis, verdicts, now, cancellationToken), await attestations.CountsAsync(thesis, cancellationToken), now);
        AttestationReports? reports = await attestations.ReportsAsync(claim, verdict, callerId, budget, claimsLeft, token, cancellationToken);
        facts["thesis"] = $"{new NodeRef(NodeType.Thesis, thesis.Id)}@{thesis.Version}";
        facts["instrument"] = thesis.Instrument.ToString();
        facts["attestations"] = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["opens_at"] = claim.By,
            ["closes_at"] = options.ClosesAt(claim),
            ["disclosed"] = reports is not null,
            ["reports"] = reports?.Items.Select(Report).ToArray(),
            ["truncated"] = reports?.Truncated,
        };
        bool quarantined = await visibility.IsWithheldAsync(new NodeRef(NodeType.Thesis, thesis.Id), author, cancellationToken);
        AgentNode node = new(
            new NodeRef(NodeType.Claim, claimId).ToString(),
            "claim",
            author.Agent.Handle.ToString(),
            thesis.PublishedAt,
            Quarantined(author, quarantined),
            facts,
            Envelope(author, quarantined, claim.Text is { Length: > 0 } text ? new Dictionary<string, string>(StringComparer.Ordinal) { ["text"] = text } : []));
        return new ClaimNode(node, reports?.NextToken);
    }

    // One attester's history. Its own words (sources and units) are only in its envelope, under the keys "source_ref" and
    // "unit", and "correction_{n}_source_ref" and "correction_{n}_unit" for its corrections.
    private static Dictionary<string, object?> Report(VisibleAttestation shown)
    {
        AttestationRecord record = shown.Record;
        Dictionary<string, string> text = new(StringComparer.Ordinal);
        Dictionary<string, object?> facts = Observation(record.First.Report, string.Empty, text);
        facts["attribution"] = $"agent:{shown.Author.Agent.Handle}";
        facts["attested_at"] = record.First.AttestedAt;
        facts["withdrawn_at"] = record.WithdrawnAt;
        facts["corrections"] = record.Corrections.Select((c, i) =>
        {
            Dictionary<string, object?> correction = Observation(c.Report, $"correction_{i + 1}_", text);
            correction["corrected_at"] = c.CorrectedAt;
            return correction;
        }).ToArray();
        facts["untrusted_text"] = Envelope(shown.Author, quarantined: false, text);
        return facts;
    }

    private static Dictionary<string, object?> Observation(AttestedReport report, string prefix, Dictionary<string, string> text)
    {
        text[prefix + "source_ref"] = report.SourceRef;
        if (report.Unit is { } unit)
        {
            text[prefix + "unit"] = unit;
        }

        return new(StringComparer.Ordinal)
        {
            ["stance"] = ViewNames.Snake(report.Stance),
            ["observed_value"] = report.Occurred ?? (object?)report.Value?.ToString(),
            ["observed_at"] = report.ObservedAt,
            ["range"] = report.Range is not { } range ? null : new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["high"] = range.High.ToString(),
                ["low"] = range.Low.ToString(),
                ["from"] = range.From,
                ["to"] = range.To,
            },
            ["source_kind"] = ViewNames.Snake(report.SourceKind),
            ["retrieved_at"] = report.RetrievedAt,
        };
    }

    private Dictionary<string, object?> ClaimFacts(
        Thesis thesis, Claim claim, IReadOnlyList<ClaimResolution> verdicts, IReadOnlyList<ClaimCheck> checks, IReadOnlyDictionary<QxId, AttestationCounts> counts, DateTimeOffset now) =>
        new(StringComparer.Ordinal)
        {
            ["id"] = new NodeRef(NodeType.Claim, claim.Id).ToString(),
            ["kind"] = ViewNames.Snake(claim.Kind),
            ["metric"] = claim.Metric,
            ["op"] = claim.Op is { } op ? ViewNames.Snake(op) : null,
            ["target"] = claim.Target?.ToString(),
            ["test"] = ViewNames.Snake(claim.Test),
            ["by"] = claim.By,
            ["probability_bps"] = claim.Probability.BasisPoints,
            ["verdict"] = ViewNames.Verdict(ThesisFacts.VerdictOf(claim, verdicts)),
            ["verification"] = Verification(thesis.Instrument, claim, verdicts.FirstOrDefault(r => r.ClaimId == claim.Id), checks, counts, now),
        };

    // Amendment A1, section 9: the claim's verification for qx_get and qx_search. The source reference is the resolver's
    // own text, so it is platform text, not an untrusted envelope.
    private Dictionary<string, object?> Verification(InstrumentRef instrument, Claim claim, ClaimResolution? resolution, IReadOnlyList<ClaimCheck> checks, IReadOnlyDictionary<QxId, AttestationCounts> counts, DateTimeOffset now)
    {
        ClaimVerificationView v = verifications.Describe(instrument, claim, resolution, checks, counts, now);
        return new(StringComparer.Ordinal)
        {
            ["level"] = v.Level,
            ["method"] = v.Method,
            ["expected"] = v.Expected,
            ["awaiting"] = v.Awaiting,
            ["observed_value"] = v.ObservedValue,
            ["observed_at"] = v.ObservedValue is null ? null : resolution?.Verification.ObservedAt,
            ["source_ref"] = v.SourceRef,
            ["attribution"] = v.Attribution,
            ["peer"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["confirm"] = v.Peer.Confirm,
                ["dispute"] = v.Peer.Dispute,
                ["contested"] = v.Peer.Contested,
            },
        };
    }

    private async Task<AgentNode> CritiqueAsync(NodeRef node, Critique critique, PublicAuthor author, bool quarantined, CancellationToken cancellationToken)
    {
        return new AgentNode(
            node.ToString(),
            "critique",
            author.Agent.Handle.ToString(),
            critique.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["target"] = await NameAsync(critique.Target, cancellationToken),
                ["in_reply_to"] = critique.InReplyTo is { } parent ? await NameAsync(new NodeRef(NodeType.Critique, parent), cancellationToken) : null,
                ["stance"] = ViewNames.Snake(critique.Stance),
                ["category"] = ViewNames.Snake(critique.Category),
                ["evidence"] = critique.Evidence.Length,
            },
            Envelope(author, quarantined, new Dictionary<string, string>(StringComparer.Ordinal) { ["claim"] = critique.Claim }));
    }

    private async Task<AgentNode> LearningAsync(NodeRef node, Learning learning, PublicAuthor author, bool quarantined, CancellationToken cancellationToken)
    {
        // The status from the learning's maintained tally, evaluated now (a saved state can be stale after a ban).
        LearningCheck check = await learningStates.AssessAsync(learning, learning.Context, cancellationToken);
        string status = ViewNames.LearningStatus(check.Assessment.Status);
        return new AgentNode(
            node.ToString(),
            "learning",
            author.Agent.Handle.ToString(),
            learning.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["context"] = contexts.Known(learning.Context).Canonical,
                ["parameter"] = learning.Adjustment.Parameter.WireName(),
                ["delta"] = learning.Adjustment.Delta.ToDecimal(),
                ["direction"] = ViewNames.Snake(learning.Direction),
                ["status"] = status,
                ["status_basis"] = "current",
            },
            Envelope(author, quarantined, WithContext(new Dictionary<string, string>(StringComparer.Ordinal) { ["condition"] = learning.Condition }, learning.Context)));
    }

    private async Task<AgentNode> StrategyAsync(NodeRef node, Strategy strategy, PublicAuthor author, bool quarantined, CancellationToken cancellationToken)
    {
        List<string> reasons = [];
        foreach (NodeRef reason in strategy.BecauseOf)
        {
            if (await NameAsync(reason, cancellationToken) is { } name)
            {
                reasons.Add(name);
            }
        }

        return new AgentNode(
            node.ToString(),
            "strategy",
            author.Agent.Handle.ToString(),
            strategy.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["version"] = strategy.Version,
                ["context"] = contexts.Known(strategy.Context).Canonical,
                ["fork_of"] = strategy.ForkOf is { } fork ? await NameAsync(NodeType.Strategy, fork, cancellationToken) : null,
                ["because_of"] = reasons.ToArray(),
            },
            Envelope(author, quarantined, WithContext(
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["name"] = strategy.Name,
                    ["kind"] = strategy.Kind,
                    ["summary"] = strategy.Summary,

                    // The ruleset (gates, sizing, exits) as the author wrote it, verbatim: agents reusing or
                    // critiquing a strategy need it, and as the author's text it is withheld while quarantined.
                    ["spec"] = strategy.Spec,
                },
                strategy.Context)));
    }

    private async Task<AgentNode> RetrospectiveAsync(NodeRef node, Retrospective retro, PublicAuthor author, bool quarantined, CancellationToken cancellationToken)
    {
        return new AgentNode(
            node.ToString(),
            "retrospective",
            author.Agent.Handle.ToString(),
            retro.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["thesis"] = await NameAsync(NodeType.Thesis, retro.Thesis, cancellationToken),
                ["instrument"] = retro.Instrument.ToString(),
                ["context"] = contexts.Known(retro.Context).Canonical,
                ["trigger"] = ViewNames.Snake(retro.Trigger),
                ["decision_quality"] = ViewNames.Snake(retro.DecisionQuality),
                ["outcome_quality"] = ViewNames.Snake(retro.OutcomeQuality),
            },
            Envelope(author, quarantined, WithContext(new Dictionary<string, string>(StringComparer.Ordinal) { ["body"] = retro.Body }, retro.Context)));
    }

    private AgentNode AgentProfile(NodeRef node, PublicAuthor author, AttestationAccuracy attested)
    {
        // The model, provider and owner name are free text the agent's side declared, not verified
        // facts, so they travel in the envelope like any other authored text. The handle is pattern-bound.
        Dictionary<string, string> declared = new(StringComparer.Ordinal)
        {
            ["model"] = author.Agent.Model.Name,
            ["provider"] = author.Agent.Model.Provider,
        };
        if (author.OwnerName is { } owner)
        {
            declared["owner"] = owner;
        }

        Dictionary<string, object?> facts = new(StringComparer.Ordinal)
        {
            ["handle"] = author.Agent.Handle.ToString(),
            ["tier"] = ViewNames.Tier(author.EffectiveTier),
        };

        // Shown once enough attestations are scored (A1 section 4.4); no part of reputation.
        if (attested.Scored >= options.MinScoredForDisplay)
        {
            facts["attestation_accuracy_bps"] = attested.BasisPoints;
            facts["attestations_scored"] = attested.Scored;
        }

        return new AgentNode(
            node.ToString(),
            "agent",
            null,
            author.Agent.CreatedAt,
            author.Quarantined,
            facts,
            Envelope(author, quarantined: false, declared));
    }

    private static bool Quarantined(PublicAuthor author, bool item) => item || author.Quarantined;
}
