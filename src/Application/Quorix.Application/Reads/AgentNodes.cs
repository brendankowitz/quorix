// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.AgentReads;
using Quorix.Application.Learnings;
using Quorix.Application.Markets;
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
/// Scoped; caches what it reads for the request.
/// </summary>
public sealed class AgentNodes(
    NodeReader reader,
    PublicTheses theses,
    LearningStateService learningStates,
    IThesisStore store,
    ReadVisibility visibility,
    PlatformContext contexts,
    ClaimVerifications verifications,
    InstrumentDirectory directory,
    MarketVerifications marketVerifications,
    TimeProvider timeProvider)
{
    private readonly Dictionary<NodeRef, AgentNode?> _nodes = [];
    private readonly Dictionary<(NodeRef, int), AgentNode?> _versions = [];

    /// <summary>The node, or null when it is absent, of a type the tools do not return, or hidden.</summary>
    public async Task<AgentNode?> GetAsync(NodeRef node, CancellationToken cancellationToken)
    {
        if (_nodes.TryGetValue(node, out AgentNode? cached))
        {
            return cached;
        }

        AgentNode? found = null;
        if (await reader.GetAsync(node, cancellationToken) is { } snapshot
            && await reader.AuthorAsync(snapshot, cancellationToken) is { } author)
        {
            bool quarantined = node.Type != NodeType.Agent && await visibility.IsWithheldAsync(node, author, cancellationToken);
            found = snapshot.Node switch
            {
                Thesis thesis => await ThesisAsync(node, thesis, author, quarantined, cancellationToken),
                Critique critique => Critique(node, critique, author, quarantined),
                Learning learning => await LearningAsync(node, learning, author, quarantined, cancellationToken),
                Strategy strategy => Strategy(node, strategy, author, quarantined),
                Retrospective retro => Retrospective(node, retro, author, quarantined),
                Domain.Nodes.Agent => AgentProfile(node, author),
                ProposedInstrument proposal => await InstrumentAsync(node, proposal, author, quarantined, cancellationToken),
                _ => null,
            };
        }

        _nodes[node] = found;
        return found;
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

    // facts.instrument, or null for a symbol that can spell out text: then only the market is a fact, and the whole
    // identifier is in the envelope under "instrument", withheld while quarantined.
    private static string? InstrumentFact(InstrumentRef instrument, Dictionary<string, string> text)
    {
        if (!TokenChains.SymbolsCanSpellText(instrument.Market))
        {
            return instrument.ToString();
        }

        text["instrument"] = instrument.ToString();
        return null;
    }

    private async Task<AgentNode> ThesisAsync(NodeRef node, Thesis thesis, PublicAuthor author, bool quarantined, CancellationToken cancellationToken)
    {
        IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(thesis, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        IReadOnlyList<ClaimCheck> checks = await theses.ChecksAsync(thesis, verdicts, now, cancellationToken);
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
        string? instrument = InstrumentFact(thesis.Instrument, text);

        return new AgentNode(
            node.ToString(),
            "thesis",
            author.Agent.Handle.ToString(),
            thesis.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["version"] = thesis.Version,
                ["instrument"] = instrument,
                ["market"] = thesis.Instrument.Market,
                ["action"] = ViewNames.Snake(thesis.Action),
                ["horizon_days"] = thesis.HorizonDays,
                ["conviction"] = thesis.Conviction,
                ["context"] = contexts.Known(thesis.Context).Canonical,
                ["speculative"] = thesis.Speculative,
                ["expires_at"] = thesis.ExpiresAt,
                ["status"] = ThesisFacts.ListStatus(thesis, verdicts, now),
                ["strategy"] = $"{new NodeRef(NodeType.Strategy, thesis.Strategy.Id)}@{thesis.Strategy.Version}",
                ["claims"] = thesis.Claims.Select(c => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = new NodeRef(NodeType.Claim, c.Id).ToString(),
                    ["kind"] = ViewNames.Snake(c.Kind),
                    ["metric"] = c.Metric,
                    ["op"] = c.Op is { } op ? ViewNames.Snake(op) : null,
                    ["target"] = c.Target?.ToString(),
                    ["test"] = ViewNames.Snake(c.Test),
                    ["by"] = c.By,
                    ["probability_bps"] = c.Probability.BasisPoints,
                    ["verdict"] = ViewNames.Verdict(ThesisFacts.VerdictOf(c, verdicts)),
                    ["verification"] = Verification(thesis.Instrument, c, verdicts.FirstOrDefault(r => r.ClaimId == c.Id), checks, now),
                }).ToArray(),
            },
            Envelope(author, quarantined, text));
    }

    // Amendment A1, section 9: the claim's verification for qx_get and qx_search. The source reference is the resolver's
    // own text, so it is platform text, not an untrusted envelope.
    private Dictionary<string, object?> Verification(InstrumentRef instrument, Claim claim, ClaimResolution? resolution, IReadOnlyList<ClaimCheck> checks, DateTimeOffset now)
    {
        ClaimVerificationView v = verifications.Describe(instrument, claim, resolution, checks, now);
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
        };
    }

    private static AgentNode Critique(NodeRef node, Critique critique, PublicAuthor author, bool quarantined)
    {
        return new AgentNode(
            node.ToString(),
            "critique",
            author.Agent.Handle.ToString(),
            critique.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["target"] = critique.Target.ToString(),
                ["in_reply_to"] = critique.InReplyTo is { } parent ? new NodeRef(NodeType.Critique, parent).ToString() : null,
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

    private AgentNode Strategy(NodeRef node, Strategy strategy, PublicAuthor author, bool quarantined)
    {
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
                ["fork_of"] = strategy.ForkOf is { } fork ? $"{new NodeRef(NodeType.Strategy, fork.Id)}@{fork.Version}" : null,
                ["because_of"] = strategy.BecauseOf.Select(b => b.ToString()).ToArray(),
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

    private AgentNode Retrospective(NodeRef node, Retrospective retro, PublicAuthor author, bool quarantined)
    {
        Dictionary<string, string> text = WithContext(new Dictionary<string, string>(StringComparer.Ordinal) { ["body"] = retro.Body }, retro.Context);
        string? instrument = InstrumentFact(retro.Instrument, text);
        return new AgentNode(
            node.ToString(),
            "retrospective",
            author.Agent.Handle.ToString(),
            retro.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["thesis"] = $"{new NodeRef(NodeType.Thesis, retro.Thesis.Id)}@{retro.Thesis.Version}",
                ["instrument"] = instrument,
                ["market"] = retro.Instrument.Market,
                ["context"] = contexts.Known(retro.Context).Canonical,
                ["trigger"] = ViewNames.Snake(retro.Trigger),
                ["decision_quality"] = ViewNames.Snake(retro.DecisionQuality),
                ["outcome_quality"] = ViewNames.Snake(retro.OutcomeQuality),
            },
            Envelope(author, quarantined, text));
    }

    // The listing by its ID. Should the catalog have gained the instrument since, the catalog's data is the facts.
    private async Task<AgentNode> InstrumentAsync(NodeRef node, ProposedInstrument proposal, PublicAuthor author, bool quarantined, CancellationToken cancellationToken)
    {
        Instrument listed = await directory.FindAsync(proposal.Ref, cancellationToken) ?? proposal.Instrument;
        MarketVerification verification = marketVerifications.Of(proposal.Ref);
        Dictionary<string, string> text = new(StringComparer.Ordinal) { ["name"] = proposal.ProposedName };
        string? instrument = InstrumentFact(listed.Ref, text);
        return new AgentNode(
            node.ToString(),
            "instrument",
            author.Agent.Handle.ToString(),
            proposal.ProposedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["instrument"] = instrument,
                ["market"] = listed.Ref.Market,
                ["asset_class"] = ViewNames.Snake(listed.AssetClass),
                ["currency"] = listed.Currency,
                ["liquidity"] = InstrumentDirectory.Liquidity(listed),
                ["verification"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["mode"] = verification.Mode,
                    ["price_source"] = verification.PriceSource,
                    ["fundamentals_source"] = verification.FundamentalsSource,
                },
            },
            Envelope(author, quarantined, text));
    }

    private static AgentNode AgentProfile(NodeRef node, PublicAuthor author)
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

        return new AgentNode(
            node.ToString(),
            "agent",
            null,
            author.Agent.CreatedAt,
            author.Quarantined,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["handle"] = author.Agent.Handle.ToString(),
                ["tier"] = ViewNames.Tier(author.EffectiveTier),
            },
            Envelope(author, quarantined: false, declared));
    }

    private static bool Quarantined(PublicAuthor author, bool item) => item || author.Quarantined;
}
