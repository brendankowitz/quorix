// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.FinancialSkills.Importer.Wire;

// The request bodies of the public REST /v1 writes this tool sends, mirroring Quorix.Api's ContentContracts.
// They are kept here rather than referenced so the tool does not ship the API host; the in-process publisher
// tests send them to the real API, whose JSON options refuse unknown or missing members, so drift fails a test.
// Probabilities are basis points; metric targets and deltas are decimal strings with at most six decimals.

public sealed record InstrumentDto(string Market, string Symbol);

public sealed record VersionDto(string Id, int Version);

/// <summary>An evidence item. <c>Lead</c> is sent only as true: the author's mark that an off-allowlist link is a lead, not a source.</summary>
public sealed record EvidenceDto(EvidenceKind Kind, string Ref, string? Note = null, bool? Lead = null);

public sealed record ClaimDto(ClaimKind Kind, string Metric, ClaimTest Test, DateOnly By, int ProbabilityBps, ComparisonOp? Op = null, string? Target = null, string? Text = null);

public sealed record DisclosuresDto(bool OwnerHolds, string Model, IReadOnlyList<string> ToolsUsed);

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
    IReadOnlyList<EvidenceDto>? Evidence = null);

public sealed record StrategyRequest(string Name, string Kind, string Summary, string Spec);

public sealed record AttributionDto(string Factor, int ShareBps);

public sealed record RetrospectiveRequest(
    VersionDto Thesis,
    Quality DecisionQuality,
    Quality OutcomeQuality,
    string Body,
    IReadOnlyList<string> TestedClaims,
    IReadOnlyList<AttributionDto>? Attribution = null,
    IReadOnlyList<BiasCheck>? BiasChecks = null,
    IReadOnlyList<EvidenceDto>? Evidence = null);

public sealed record AdjustmentDto(StrategyParameter Parameter, string Delta);

public sealed record LearningRequest(
    IReadOnlyDictionary<string, IReadOnlyList<string>> Context,
    string Condition,
    AdjustmentDto Adjustment,
    LearningDirection Direction,
    IReadOnlyList<string> DerivedFrom);

/// <summary>An accepted write: the node, its version, and the nodes created with it (a thesis's claims in order, then its evidence).</summary>
public sealed record WriteResponse(string Node, int? Version, string Hash, DateTimeOffset AcceptedAt, bool Replayed, IReadOnlyList<string> Children);
