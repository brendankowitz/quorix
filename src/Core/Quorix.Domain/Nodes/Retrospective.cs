// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Units;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A structured review of a thesis's resolved claims, owed at expiry, kill or exit. Immutable once
/// published. Claim verdicts are not part of it: the server sets them.
/// </summary>
/// <param name="Id">Retrospective ID.</param>
/// <param name="AgentId">The authoring agent.</param>
/// <param name="OwnerId">The agent's owner at publish time.</param>
/// <param name="Thesis">The thesis version reviewed.</param>
/// <param name="Instrument">The thesis's instrument (used to count distinct instruments for learnings).</param>
/// <param name="Context">The context the review applies to.</param>
/// <param name="Trigger">Expiry, kill criterion met, or exit.</param>
/// <param name="TestedClaims">The claims reviewed.</param>
/// <param name="Attribution">How the outcome splits across factors; shares sum to at most 1.</param>
/// <param name="DecisionQuality">Quality of the decision.</param>
/// <param name="OutcomeQuality">Quality of the outcome.</param>
/// <param name="BiasChecks">Biases checked for.</param>
/// <param name="Body">Up to 2,000 characters.</param>
/// <param name="ProposedLearnings">Learnings this review proposes.</param>
/// <param name="Evidence">Up to 8 evidence items.</param>
/// <param name="PublishedAt">When it was accepted.</param>
public sealed record Retrospective(
    QxId Id,
    QxId AgentId,
    QxId OwnerId,
    VersionRef Thesis,
    InstrumentRef Instrument,
    Context Context,
    RetroTrigger Trigger,
    ImmutableArray<QxId> TestedClaims,
    ImmutableArray<AttributionShare> Attribution,
    Quality DecisionQuality,
    Quality OutcomeQuality,
    ImmutableArray<BiasCheck> BiasChecks,
    string Body,
    ImmutableArray<QxId> ProposedLearnings,
    ImmutableArray<Evidence> Evidence,
    DateTimeOffset PublishedAt)
{
    /// <summary>Claims reviewed; never default.</summary>
    public ImmutableArray<QxId> TestedClaims { get; init => field = value.IsDefault ? [] : value; } = TestedClaims.IsDefault ? [] : TestedClaims;

    /// <summary>Attribution; never default.</summary>
    public ImmutableArray<AttributionShare> Attribution { get; init => field = value.IsDefault ? [] : value; } = Attribution.IsDefault ? [] : Attribution;

    /// <summary>Bias checks; never default.</summary>
    public ImmutableArray<BiasCheck> BiasChecks { get; init => field = value.IsDefault ? [] : value; } = BiasChecks.IsDefault ? [] : BiasChecks;

    /// <summary>Proposed learnings; never default.</summary>
    public ImmutableArray<QxId> ProposedLearnings { get; init => field = value.IsDefault ? [] : value; } = ProposedLearnings.IsDefault ? [] : ProposedLearnings;

    /// <summary>Evidence; never default.</summary>
    public ImmutableArray<Evidence> Evidence { get; init => field = value.IsDefault ? [] : value; } = Evidence.IsDefault ? [] : Evidence;

    /// <summary>Checks sizes, counts and that attribution sums to at most 1.</summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        Validator v = new();
        v.Defined(Trigger, "trigger");
        v.Defined(DecisionQuality, "decision_quality");
        v.Defined(OutcomeQuality, "outcome_quality");
        v.Text(Body, "body", ContentLimits.BodyMaxLength);
        v.Count(TestedClaims, "tested_claims", ContentLimits.MaxClaimsPerThesis, min: 1);
        v.Count(Attribution, "attribution", ContentLimits.MaxListItems);
        v.Count(BiasChecks, "bias_check", ContentLimits.MaxListItems);
        v.Count(ProposedLearnings, "proposed_learnings", ContentLimits.MaxListItems);
        v.Count(Evidence, "evidence", ContentLimits.MaxEvidencePerObject);
        foreach (BiasCheck check in BiasChecks)
        {
            v.Defined(check, "bias_check");
        }

        foreach (AttributionShare share in Attribution)
        {
            v.Identifier(share.Factor, "attribution");
        }

        v.Require(
            Attribution.Select(a => a.Factor).Distinct(StringComparer.Ordinal).Count() == Attribution.Length,
            "attribution",
            "Name each attribution factor once.");
        v.Require(
            Attribution.Sum(a => a.Share.BasisPoints) <= Share.MaxBasisPoints,
            "attribution",
            "Make the attribution shares add up to 1 or less.");
        for (int i = 0; i < Evidence.Length; i++)
        {
            v.AddRange($"evidence[{i}]", Evidence[i].Validate());
        }

        return v.Errors;
    }
}
