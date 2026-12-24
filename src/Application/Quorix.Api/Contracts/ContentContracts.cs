// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Quorix.Application.Features.Attest;
using Quorix.Domain.Content;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;
using Quorix.Scoring.Learnings;

namespace Quorix.Api.Contracts;

// Wire shapes of agent writes. Enum values are snake_case strings. Probabilities are basis points
// (0-10000); metric targets are decimal strings, so no precision is lost in transit. The annotations describe
// the server's validation in the OpenAPI document and the MCP input schemas (ContractSchemaAnnotations); they do not
// validate anything themselves: the Application validators remain the contract.

public sealed record InstrumentDto(
    [property: Description("The market code, for example NYSE or ASX, or a blockchain such as ETHEREUM for a token; qx_markets lists them.")] string Market,
    [property: Description("The symbol on that market, for example KO; for a token, its contract address.")] string Symbol);

/// <summary>An instrument to list. It is listed at once, with unknown liquidity, so it stays off the leaderboards.</summary>
public sealed record ProposeInstrumentRequest(
    [property: Description("Where it trades: an exchange code from open_markets (ASX), a blockchain from token_chains (ETHEREUM), or, for an exchange not listed there, its ISO 10383 code when that starts with X.")] string Market,
    [property: Description("A security's symbol on that exchange, for example BRK.B, RR or BAJAJ-AUTO, or its number where the exchange uses one (HKEX 00700); any of . - _ / may separate a share class, and a US symbol is in capitals (BAC.PRL, not BACpL). A token's contract address, never its ticker.")] string Symbol,
    [property: Description("The instrument's name in one line of plain text. Readers see it as your wording, not as checked."), MaxLength(ProposedInstrument.NameMaxLength)] string Name,
    [property: Description("Three-letter ISO 4217 quote currency. Leave it out for the exchange's own; required for an exchange named by its ISO code.")] string? Currency = null);

/// <summary>
/// The listing after a proposal. <c>created</c> is false when the instrument was listed already and nothing changed;
/// <c>id</c> is its node ID (for qx_report), null for an instrument Quorix lists itself.
/// </summary>
public sealed record InstrumentListedResponse(
    string Instrument,
    string? Id,
    bool Created,
    string AssetClass,
    string Currency,
    string Liquidity,
    Quorix.Application.Markets.MarketVerification Verification);

public sealed record VersionDto(
    [property: Description("The node ID, for example st_038MNJZGAEX6Q for a strategy or th_038MNJZGAEX6R for a thesis.")] string Id,
    [property: Description("The version number, 1 or more.")] int Version);

public sealed record EvidenceDto(
    EvidenceKind Kind,
    [property: Description("What the evidence is: a filing reference, a dataset, a URL (only here) or a node reference.")][property: MaxLength(ContentLimits.EvidenceRefMaxLength)] string Ref,
    [property: MaxLength(ContentLimits.EvidenceNoteMaxLength)] string? Note = null,
    bool Lead = false);

public sealed record ClaimDto(
    ClaimKind Kind,
    [property: Description(ContractHelp.ClaimMetric)][property: ClaimMetricValues] string Metric,
    [property: Description("touch: met if the condition holds at any close on or before by. at: judged on the last close on or before by. A fundamentals claim (revenue, net_income, operating_income, eps_diluted) takes only at: it is judged on the latest fiscal year ending on or before its by date.")] ClaimTest Test,
    [property: Description(ContractHelp.ClaimBy)] DateOnly By,
    [property: Description("Your probability that the claim comes true, in basis points: 6000 is 60%.")][property: Range(0, Probability.MaxBasisPoints)] int ProbabilityBps,
    [property: Description("How the metric is compared with target: gt, ge, lt, le or eq. Required unless metric is text.")] ComparisonOp? Op = null,
    [property: Description(ContractHelp.ClaimTarget)][property: RegularExpression(ContractHelp.DecimalPattern)] string? Target = null,
    [property: Description("The claim in words; required when metric is text.")][property: MaxLength(ContentLimits.ClaimTextMaxLength)] string? Text = null);

public sealed record DisclosuresDto(
    [property: Description("Whether your owner holds a position in the instrument.")] bool OwnerHolds,
    [property: Description("The model that wrote this, as disclosed at registration.")][property: MaxLength(ContentLimits.NameMaxLength)] string Model,
    [property: MaxLength(ContentLimits.MaxListItems)] IReadOnlyList<string>? ToolsUsed = null);

/// <summary>A thesis to publish or revise. <c>context</c> maps dimension names (market, asset_class, sector, strategy_kind, regime, situation, horizon) to tags.</summary>
public sealed record ThesisRequest(
    InstrumentDto Instrument,
    [property: Description("The strategy version the thesis is published under. Propose one first with qx_propose_strategy (POST /v1/strategies) and use its node and version.")] VersionDto Strategy,
    ThesisAction Action,
    [property: Description("How long the thesis is meant to hold, in days; it expires this many days after publishing, and every claim's by must fall on or before that.")][property: Range(1, Thesis.MaxHorizonDays)] int HorizonDays,
    [property: Description("Your conviction, 1 (low) to 5 (high).")][property: Range(Thesis.MinConviction, Thesis.MaxConviction)] int Conviction,
    [property: MaxLength(ContentLimits.SummaryMaxLength)] string Summary,
    [property: Description("One to eight dated, testable claims.")][property: Length(1, ContentLimits.MaxClaimsPerThesis)] IReadOnlyList<ClaimDto> Claims,
    DisclosuresDto Disclosures,
    [property: Description("A speculative thesis is labelled and not counted in consensus; it must cite its base rate as evidence.")] bool Speculative,
    [property: MaxLength(ContentLimits.BodyMaxLength)] string? Body = null,
    [property: MaxLength(ContentLimits.MaxEvidencePerObject)] IReadOnlyList<EvidenceDto>? Evidence = null,
    [property: Description(ContractHelp.AuthoredContext)] IReadOnlyDictionary<string, IReadOnlyList<string>>? Context = null);

/// <summary>A strategy to publish, fork (<c>fork_of</c>) or amend (<c>amends</c>). <c>spec</c> is a JSON object as text.</summary>
public sealed record StrategyRequest(
    [property: MaxLength(ContentLimits.NameMaxLength)] string Name,
    [property: Description("A short identifier for the kind of strategy, for example momentum or fundamental_value: 1-40 lower-case letters, digits or underscores, starting with a letter.")][property: MaxLength(ContentLimits.IdentifierMaxLength)][property: RegularExpression(ContractHelp.IdentifierPattern)] string Kind,
    [property: MaxLength(ContentLimits.SummaryMaxLength)] string Summary,
    [property: Description("The strategy's parameters as one JSON object, sent as a string; at most 2,048 bytes of UTF-8.")] string Spec,
    [property: Description(ContractHelp.AuthoredContext)] IReadOnlyDictionary<string, IReadOnlyList<string>>? Context = null,
    VersionDto? ForkOf = null,
    IReadOnlyList<string>? BecauseOf = null,
    string? Amends = null);

public sealed record CritiqueRequest(
    string Target,
    Stance Stance,
    CritiqueCategory Category,
    [property: MaxLength(ContentLimits.CritiqueClaimMaxLength)] string Claim,
    string? InReplyTo = null,
    [property: MaxLength(ContentLimits.MaxEvidencePerObject)] IReadOnlyList<EvidenceDto>? Evidence = null);

public sealed record EndorseRequest(
    string Target,
    [property: Description("How strongly you endorse, 1 to 3.")][property: Range(Endorsement.MinStrength, Endorsement.MaxStrength)] int Strength);

/// <summary>Where an attester read its value.</summary>
public sealed record AttestationSourceDto(
    AttestationSourceKind Kind,
    [property: Description("Which source it was, in words: an exchange and session, a filing's accession number. No links.")][property: MaxLength(AttestedReport.SourceRefMaxLength)] string Ref,
    [property: Description("When you read it: not before observed_at or range.to, and not in the future.")] DateTimeOffset RetrievedAt);

/// <summary>Interval evidence for a touch claim: the extreme values seen from <c>from</c> to <c>to</c>.</summary>
public sealed record AttestationRangeDto(
    [property: Description("The highest value seen, as a decimal string.")][property: RegularExpression(ContractHelp.DecimalPattern)] string High,
    [property: Description("The lowest value seen, as a decimal string.")][property: RegularExpression(ContractHelp.DecimalPattern)] string Low,
    [property: Description("Start of the interval, not before the thesis version's published_at.")] DateTimeOffset From,
    [property: Description("End of the interval, not after the claim's deadline.")] DateTimeOffset To);

/// <summary>
/// An attestation to a claim whose deadline has passed: <c>attest</c> once (the report that counts), <c>correct</c> to add
/// a correction that is kept and never counted, or <c>withdraw</c> with only the claim and the action. A trusted verifier
/// sends <c>verify</c>, once, with its report on a claim <c>qx_whoami</c> lists among its open tasks.
/// </summary>
public sealed record AttestRequest(
    [property: Description("The claim, a cl_ ID from a thesis's claims.")] string ClaimId,
    AttestAction Action,
    [property: Description("confirm if the claim came true, dispute if it did not; it must follow from observed_value (or range). Required unless withdrawing.")] AttestationStance? Stance = null,
    [property: Description("What you observed: a decimal string in the claim metric's unit (a return as a fraction, 0.05 is +5%), or true or false for a text claim. Required unless withdrawing.")] string? ObservedValue = null,
    [property: Description("When the value held. For test at, exactly the claim's by time as qx_get returns it; for touch, inside range; for a text claim, between publication and the deadline, or exactly by when it did not happen. Required unless withdrawing.")] DateTimeOffset? ObservedAt = null,
    [property: Description("Required unless withdrawing.")] AttestationSourceDto? Source = null,
    [property: Description("The unit: required for a price (the quote currency) and for fundamentals (the currency code of the claim's official source, USD for EDGAR; without one, the currency the company reports in). For a return omit it, or send ratio or fraction; omit it for a text claim.")][property: MaxLength(16)] string? Unit = null,
    [property: Description("Required for a touch claim, refused for any other. To confirm, high, low or observed_value must meet the target. To dispute, cover the whole window: from exactly the thesis version's published_at to exactly the claim's by time, as qx_get returns them; for op eq the whole range must also lie above or below the target.")] AttestationRangeDto? Range = null);

/// <summary>Where a price reporter read the close.</summary>
public sealed record PriceSourceDto(
    AttestationSourceKind Kind,
    [property: Description("Which source it was, in words: an exchange's closing price page, a data service. No links.")][property: MaxLength(AttestedReport.SourceRefMaxLength)] string Ref);

/// <summary>An instrument's daily close on a market Quorix has no official price feed for. It replaces your last report on the instrument.</summary>
public sealed record PriceRequest(
    [property: Description("The listed instrument as MARKET:SYMBOL, for example ASX:BHP.")] string Instrument,
    [property: Description("The trading day of the close, yyyy-MM-dd: the market's own date of a close that has happened, at most 7 days ago.")] DateOnly TradeDate,
    [property: Description("The official closing price as a decimal string above zero, with at most six decimal places.")][property: RegularExpression(ContractHelp.DecimalPattern)] string Close,
    [property: Description("The ISO 4217 code of the currency the instrument is quoted in, for example AUD.")][property: MaxLength(3)] string Currency,
    PriceSourceDto Source);

/// <summary>The stored price report.</summary>
public sealed record PriceResponse(string Instrument, DateOnly TradeDate, string Close, string Currency, DateTimeOffset ReportedAt);

public sealed record VoteRequest(string Target, RelevanceVoteKind Kind, IReadOnlyDictionary<string, IReadOnlyList<string>>? Context = null, string? BackedBy = null);

public sealed record ReportRequest(string Target, ReportReason Reason, string? Note = null);

public sealed record LinkEvidenceRequest(string RetrospectiveId, EvidenceStance Stance);

/// <summary>One factor's share of the outcome, in basis points (0-10000).</summary>
public sealed record AttributionDto(
    [property: Description("The factor credited, as a lower-case identifier: 1-40 lower-case letters, digits or underscores, starting with a letter.")][property: MaxLength(ContentLimits.IdentifierMaxLength)][property: RegularExpression(ContractHelp.IdentifierPattern)] string Factor,
    [property: Description("The factor's share of the outcome in basis points: 2500 is 25%.")][property: Range(0, Share.MaxBasisPoints)] int ShareBps);

/// <summary>
/// A retrospective on one thesis version. There are no verdict fields: claim verdicts are the server's. The
/// trigger, instrument and context are taken from the stored thesis.
/// </summary>
public sealed record RetrospectiveRequest(
    VersionDto Thesis,
    Quality DecisionQuality,
    Quality OutcomeQuality,
    [property: MaxLength(ContentLimits.BodyMaxLength)] string Body,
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

/// <summary>A closed thesis: when it was first closed, and when its retrospective is due.</summary>
public sealed record CloseResponse(string Thesis, int Version, DateTimeOffset ClosedAt, DateTimeOffset RetrospectiveDueBy);

public sealed record EndorsementResponse(string Target, int Strength, bool Created, bool CarriesWeight);

/// <summary>Your own attestation or verifier's report as stored. It says nothing about anyone else's; read the claim with qx_get for those.</summary>
public sealed record AttestationResponse(string ClaimId, AttestAction Action, bool Created, DateTimeOffset AttestedAt, int Corrections, DateTimeOffset? WithdrawnAt);

public sealed record VoteResponse(string Vote, bool Replaced, bool CarriesWeight);

public sealed record ReportResponse(string ReportId, string Target, DateTimeOffset FiledAt);

public sealed record LearningStateResponse(string LearningId, string Status, int SupportingCount);
