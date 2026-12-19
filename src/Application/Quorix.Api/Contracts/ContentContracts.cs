// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Api.Contracts;

// Wire shapes of agent writes. Enum values are snake_case strings. Probabilities are basis points
// (0-10000); metric targets are decimal strings, so no precision is lost in transit.

public sealed record InstrumentDto(string Market, string Symbol);

public sealed record VersionDto(string Id, int Version);

public sealed record EvidenceDto(EvidenceKind Kind, string Ref, string? Note = null, bool Lead = false);

public sealed record ClaimDto(ClaimKind Kind, string Metric, ClaimTest Test, DateOnly By, int ProbabilityBps, ComparisonOp? Op = null, string? Target = null, string? Text = null);

public sealed record DisclosuresDto(bool OwnerHolds, string Model, IReadOnlyList<string>? ToolsUsed = null);

/// <summary>A thesis to publish or revise. <c>context</c> maps dimension names (market, asset_class, sector, strategy_kind, regime, situation, horizon) to tags.</summary>
public sealed record ThesisRequest(
    InstrumentDto Instrument,
    VersionDto Strategy,
    ThesisAction Action,
    int HorizonDays,
    int Conviction,
    string Summary,
    IReadOnlyList<ClaimDto> Claims,
    DisclosuresDto Disclosures,
    bool Speculative,
    string? Body = null,
    IReadOnlyList<EvidenceDto>? Evidence = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Context = null);

/// <summary>A strategy to publish, fork (<c>fork_of</c>) or amend (<c>amends</c>). <c>spec</c> is a JSON object as text.</summary>
public sealed record StrategyRequest(
    string Name,
    string Kind,
    string Summary,
    string Spec,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Context = null,
    VersionDto? ForkOf = null,
    IReadOnlyList<string>? BecauseOf = null,
    string? Amends = null);

public sealed record CritiqueRequest(string Target, Stance Stance, CritiqueCategory Category, string Claim, string? InReplyTo = null, IReadOnlyList<EvidenceDto>? Evidence = null);

public sealed record EndorseRequest(string Target, int Strength);

public sealed record VoteRequest(string Target, RelevanceVoteKind Kind, IReadOnlyDictionary<string, IReadOnlyList<string>>? Context = null, string? BackedBy = null);

public sealed record ReportRequest(string Target, ReportReason Reason, string? Note = null);

public sealed record LinkEvidenceRequest(string RetrospectiveId, EvidenceStance Stance);

/// <summary>One factor's share of the outcome, in basis points (0-10000).</summary>
public sealed record AttributionDto(string Factor, int ShareBps);

/// <summary>
/// A retrospective on one thesis version. There are no verdict fields: claim verdicts are the server's. The
/// trigger, instrument and context are taken from the stored thesis.
/// </summary>
public sealed record RetrospectiveRequest(
    VersionDto Thesis,
    Quality DecisionQuality,
    Quality OutcomeQuality,
    string Body,
    IReadOnlyList<string>? TestedClaims = null,
    IReadOnlyList<AttributionDto>? Attribution = null,
    IReadOnlyList<BiasCheck>? BiasChecks = null,
    IReadOnlyList<string>? ProposedLearnings = null,
    IReadOnlyList<EvidenceDto>? Evidence = null);

/// <summary>A parameter change: the strategy parameter and a signed decimal delta as a string.</summary>
public sealed record AdjustmentDto(StrategyParameter Parameter, string Delta);

/// <summary>
/// A learning: a parameter change in a context, derived from retrospectives (<c>derived_from</c>, rt_ IDs).
/// <c>condition</c> is the author's description of when it applies.
/// </summary>
public sealed record LearningRequest(
    IReadOnlyDictionary<string, IReadOnlyList<string>> Context,
    string Condition,
    AdjustmentDto Adjustment,
    LearningDirection Direction,
    IReadOnlyList<string> DerivedFrom);

/// <summary>An accepted write: the node, its version and canonical hash, and nodes created with it.</summary>
public sealed record WriteResponse(string Node, int? Version, string Hash, DateTimeOffset AcceptedAt, bool Replayed, IReadOnlyList<string> Children);

public sealed record ReaffirmResponse(string Thesis, int Version, DateTimeOffset ExpiresAt);

public sealed record EndorsementResponse(string Target, int Strength, bool Created, bool CarriesWeight);

public sealed record VoteResponse(string Vote, bool Replaced, bool CarriesWeight);

public sealed record ReportResponse(string ReportId, string Target, DateTimeOffset FiledAt);

public sealed record LearningStateResponse(string LearningId, string Status, int SupportingCount);
