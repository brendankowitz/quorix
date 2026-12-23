// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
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
/// A fact that names another node is null, or leaves it out of a list, when that node may not be shown: its ID
/// alone would point at its author.
/// A critique also follows its target and the critiques it answers (<see cref="CritiqueTargets"/>), and a retrospective
/// its thesis.
/// Scoped; caches what it reads for the request.
/// </summary>
public sealed partial class AgentNodes(
    NodeReader reader,
    PublicTheses theses,
    LearningStateService learningStates,
    IThesisStore store,
    ReadVisibility visibility,
    CritiqueTargets critiqueTargets,
    PlatformContext contexts,
    ClaimVerifications verifications,
    TimeProvider timeProvider,
    ILogger<AgentNodes> logger)
{
    private readonly Dictionary<NodeRef, AgentNode?> _nodes = [];
    private readonly Dictionary<(NodeRef, int), AgentNode?> _versions = [];
    private readonly Dictionary<(NodeRef Node, int? Version), bool> _nameable = [];
    private readonly Dictionary<NodeRef, CritiqueTarget> _critiqueTargets = [];
    private readonly Dictionary<QxId, CritiqueTarget> _critiqueParents = [];
    private readonly HashSet<NodeRef> _byIdOnly = [];

    /// <summary>
    /// The node, or null when it is absent, of a type the tools do not return, or hidden. A critique of hidden work, or a
    /// reply under a hidden critique, is hidden here; only <see cref="GetByIdAsync"/> returns it.
    /// </summary>
    public async Task<AgentNode?> GetAsync(NodeRef node, CancellationToken cancellationToken) =>
        await GetByIdAsync(node, cancellationToken) is { } found && !_byIdOnly.Contains(node) ? found : null;

    /// <summary>
    /// <see cref="GetAsync(NodeRef, CancellationToken)"/> for the ID the caller itself asked for: such a
    /// critique is returned, without the hidden node's ID and without its text.
    /// </summary>
    public async Task<AgentNode?> GetByIdAsync(NodeRef node, CancellationToken cancellationToken)
    {
        if (_nodes.TryGetValue(node, out AgentNode? cached))
        {
            return cached;
        }

        AgentNode? found = null;
        if (await reader.GetAsync(node, cancellationToken) is { } snapshot
            && await reader.VisibleAuthorAsync(snapshot, cancellationToken) is { } author)
        {
            bool? withheld = node.Type switch
            {
                NodeType.Agent => false,
                NodeType.Critique => await IsCritiqueWithheldAsync(node, author, cancellationToken),
                _ => await visibility.IsWithheldAsync(node, author, cancellationToken),
            };
            found = withheld is not { } quarantined ? null : snapshot.Node switch
            {
                Thesis thesis => await ThesisAsync(node, thesis, author, quarantined, cancellationToken),
                Critique critique => await CritiqueAsync(node, critique, author, quarantined, cancellationToken),
                Learning learning => await LearningAsync(node, learning, author, quarantined, cancellationToken),
                Strategy strategy => await StrategyAsync(node, strategy, author, quarantined, cancellationToken),
                Retrospective retro => await RetrospectiveAsync(node, retro, author, quarantined, cancellationToken),
                Domain.Nodes.Agent => AgentProfile(node, author),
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
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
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
                NodeSnapshot? snapshot = await reader.GetVisibleAsync(named, version, cancellationToken);
                shown = snapshot is not null
                    && (snapshot.Node is not Critique critique
                        || (await CritiqueTargetAsync(critique.Target, cancellationToken) != CritiqueTarget.Hidden
                            && await CritiqueParentsAsync(critique, cancellationToken) != CritiqueTarget.Hidden));
                if (shown)
                {
                    // A quarantined node is still named. This finds one whose own history is too long to read.
                    await visibility.IsQuarantinedAsync(named, cancellationToken);
                }
            }
            catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
            {
                LogUnreadable(logger, named.ToString(), exception.GetType().Name);
                shown = false;
            }

            _nameable[(named, version)] = shown;
        }

        return shown ? named.ToString() : null;
    }

    // Null for a critique whose own moderation does not read: it is logged and reads as absent, as in a list.
    private async Task<bool?> IsCritiqueWithheldAsync(NodeRef critique, PublicAuthor author, CancellationToken cancellationToken)
    {
        try
        {
            return await critiqueTargets.IsWithheldAsync(critique, author, cancellationToken);
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadable(logger, critique.ToString(), exception.GetType().Name);
            return null;
        }
    }

    // A target that cannot be read cannot be judged, so it is logged and counts as hidden.
    private async Task<CritiqueTarget> CritiqueTargetAsync(NodeRef target, CancellationToken cancellationToken)
    {
        if (!_critiqueTargets.TryGetValue(target, out CritiqueTarget found))
        {
            try
            {
                found = await critiqueTargets.OfAsync(target, cancellationToken);
            }
            catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
            {
                LogUnreadable(logger, target.ToString(), exception.GetType().Name);
                found = CritiqueTarget.Hidden;
            }

            _critiqueTargets[target] = found;
        }

        return found;
    }

    // A parent that cannot be read is logged and hides the reply, as a target does.
    private async Task<CritiqueTarget> CritiqueParentsAsync(Critique critique, CancellationToken cancellationToken)
    {
        if (!_critiqueParents.TryGetValue(critique.Id, out CritiqueTarget found))
        {
            try
            {
                found = await critiqueTargets.OfParentsAsync(critique, cancellationToken) ?? CritiqueTarget.Hidden;
            }
            catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
            {
                LogUnreadable(logger, $"the critique {new NodeRef(NodeType.Critique, critique.Id)} answers", exception.GetType().Name);
                found = CritiqueTarget.Hidden;
            }

            _critiqueParents[critique.Id] = found;
        }

        return found;
    }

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

    private async Task<AgentNode> CritiqueAsync(NodeRef node, Critique critique, PublicAuthor author, bool quarantined, CancellationToken cancellationToken)
    {
        CritiqueTarget target = await CritiqueTargetAsync(critique.Target, cancellationToken);
        CritiqueTarget parents = await CritiqueParentsAsync(critique, cancellationToken);
        quarantined |= target != CritiqueTarget.Shown || parents != CritiqueTarget.Shown;
        if (target == CritiqueTarget.Hidden || parents == CritiqueTarget.Hidden)
        {
            _byIdOnly.Add(node);
        }

        return new AgentNode(
            node.ToString(),
            "critique",
            author.Agent.Handle.ToString(),
            critique.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["target"] = target == CritiqueTarget.Hidden ? null : critique.Target.ToString(),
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
        // It can quote the thesis. One that cannot be named cannot be judged either; naming it read its moderation.
        string? thesis = await NameAsync(NodeType.Thesis, retro.Thesis, cancellationToken);
        quarantined = quarantined || thesis is null || await visibility.IsThesisWithheldAsync(retro, cancellationToken);
        return new AgentNode(
            node.ToString(),
            "retrospective",
            author.Agent.Handle.ToString(),
            retro.PublishedAt,
            Quarantined(author, quarantined),
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["thesis"] = thesis,
                ["instrument"] = retro.Instrument.ToString(),
                ["context"] = contexts.Known(retro.Context).Canonical,
                ["trigger"] = ViewNames.Snake(retro.Trigger),
                ["decision_quality"] = ViewNames.Snake(retro.DecisionQuality),
                ["outcome_quality"] = ViewNames.Snake(retro.OutcomeQuality),
            },
            Envelope(author, quarantined, WithContext(new Dictionary<string, string>(StringComparer.Ordinal) { ["body"] = retro.Body }, retro.Context)));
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
