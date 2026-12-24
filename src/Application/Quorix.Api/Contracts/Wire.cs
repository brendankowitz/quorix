// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Collections.Immutable;
using Quorix.Api.Errors;
using Quorix.Application.Content;
using Quorix.Application.Features.Attest;
using Quorix.Application.Features.ProposeInstrument;
using Quorix.Application.Features.SubmitVerification;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;
using Quorix.Markets;

namespace Quorix.Api.Contracts;

/// <summary>
/// Converts wire shapes into Application inputs, collecting a field problem per bad value. Problems
/// name the field and what to send; they never repeat the value, which is caller-written.
/// </summary>
public sealed class Wire
{
    /// <summary>A retrospective's fields once its references are parsed.</summary>
    public sealed record Retro(
        VersionRef Thesis,
        ImmutableArray<QxId> TestedClaims,
        ImmutableArray<AttributionShare> Attribution,
        Quality DecisionQuality,
        Quality OutcomeQuality,
        ImmutableArray<BiasCheck> BiasChecks,
        string Body,
        ImmutableArray<QxId> ProposedLearnings,
        ImmutableArray<EvidenceInput> Evidence);

    private readonly List<FieldProblem> _errors = [];

    public bool IsValid => _errors.Count == 0;

    public IReadOnlyList<FieldProblem> Errors => _errors;

    public Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Problem() =>
        Problems.Create("invalid", "Fix the listed fields and send the request again.", errors: _errors);

    public void Fail(string path, string message) => _errors.Add(new FieldProblem(path, message));

    /// <summary>A typed reference such as <c>th_01J…</c>; with <paramref name="type"/>, a bare ID is accepted too and other types are refused.</summary>
    public NodeRef Node(string? value, string path, NodeType? type = null)
    {
        if (NodeRef.TryParse(value, out NodeRef node) && (type is null || node.Type == type))
        {
            return node;
        }

        if (type is { } expected && QxId.TryParse(value, out QxId id))
        {
            return new NodeRef(expected, id);
        }

        Fail(path, type is { } t ? $"Send a {t.Prefix()}_ ID." : "Send a typed ID such as th_… or ag_….");
        return default;
    }

    public QxId Id(string? value, string path, NodeType type) => Node(value, path, type).Id;

    public QxId? OptionalId(string? value, string path, NodeType type) => value is null ? null : Id(value, path, type);

    public ImmutableArray<byte> Key(string? value, string path)
    {
        try
        {
            byte[] key = Base64Url.DecodeFromChars(value ?? string.Empty);
            if (key.Length == AgentPublicKey.Ed25519KeyLength)
            {
                return [.. key];
            }
        }
        catch (FormatException)
        {
        }

        Fail(path, $"Send the raw {AgentPublicKey.Ed25519KeyLength}-byte Ed25519 public key as base64url.");
        return [];
    }

    public InstrumentRef Instrument(InstrumentDto? value, string path)
    {
        if (value is { Market: { } market, Symbol: { } symbol } && !market.Contains(':', StringComparison.Ordinal)
            && InstrumentRef.TryParse(market + ":" + symbol, out InstrumentRef instrument))
        {
            return instrument;
        }

        // On a market that is known, only the symbol can be wrong.
        Fail(path, OpenMarkets.Find(value?.Market?.ToUpperInvariant()) is { } known
            ? ProposeInstrument.SymbolHelp(known)
            : "Send the instrument as market and symbol, for example NYSE and KO; a token as its blockchain and contract address.");
        return default;
    }

    public VersionRef Version(VersionDto? value, string path, NodeType type) =>
        value is null ? Missing<VersionRef>(path) : new VersionRef(Id(value.Id, path + ".id", type), value.Version);

    public Context Context(IReadOnlyDictionary<string, IReadOnlyList<string>>? value, string path)
    {
        if (value is null || value.Count == 0)
        {
            return Domain.Contexts.Context.Any;
        }

        List<KeyValuePair<ContextDimension, IEnumerable<string>>> pairs = [];
        foreach ((string name, IReadOnlyList<string> tags) in value)
        {
            ContextDimension? dimension = Enum.GetValues<ContextDimension>().Cast<ContextDimension?>().FirstOrDefault(d => Domain.Contexts.Context.DimensionName(d!.Value) == name);
            if (dimension is null)
            {
                Fail(path, "Use only the dimensions market, asset_class, sector, strategy_kind, regime, situation and horizon.");
                return Domain.Contexts.Context.Any;
            }

            pairs.Add(new(dimension.Value, tags ?? []));
        }

        if (Domain.Contexts.Context.TryCreate(pairs, out Context? context, out _))
        {
            return context;
        }

        Fail(path, $"Use at most {Domain.Contexts.Context.MaxTagsPerDimension} tags per dimension, each 1-{Domain.Contexts.Context.MaxTagLength} letters, digits or underscores.");
        return Domain.Contexts.Context.Any;
    }

    /// <summary>
    /// Null entries are kept as null: JSON can hold <c>[null]</c> whatever the nullable annotations say, and
    /// the commands' validators report them as field errors.
    /// </summary>
    public ImmutableArray<EvidenceInput> Evidence(IReadOnlyList<EvidenceDto>? value) =>
        [.. (value ?? []).Select(e => e is null ? null! : new EvidenceInput(e.Kind, e.Ref, e.Note, e.Lead))];

    public ThesisContent? Thesis(ThesisRequest? request)
    {
        if (request is null)
        {
            return Missing<ThesisContent?>("body");
        }

        ImmutableArray<ClaimInput>.Builder claims = ImmutableArray.CreateBuilder<ClaimInput>();
        for (int i = 0; i < (request.Claims?.Count ?? 0); i++)
        {
            ClaimDto? claim = request.Claims![i];
            if (claim is null)
            {
                // Kept for ThesisBuilder, which reports null entries as a field error.
                claims.Add(null!);
                continue;
            }

            MetricValue? target = claim.Target is null ? null : Metric(claim.Target, $"claims[{i}].target");

            if (claim.ProbabilityBps is < 0 or > Probability.MaxBasisPoints)
            {
                Fail($"claims[{i}].probability_bps", $"Send a probability from 0 to {Probability.MaxBasisPoints} basis points.");
                continue;
            }

            claims.Add(new ClaimInput(claim.Kind, claim.Metric, claim.Op, target, claim.Test, claim.By, new Probability(claim.ProbabilityBps), claim.Text));
        }

        if (request.Disclosures is null)
        {
            Fail("disclosures", "Send disclosures with owner_holds, model and tools_used.");
            return null;
        }

        return new ThesisContent(
            Version(request.Strategy, "strategy", NodeType.Strategy),
            request.Action,
            request.HorizonDays,
            request.Conviction,
            request.Summary,
            request.Body,
            claims.ToImmutable(),
            Evidence(request.Evidence),
            Context(request.Context, "context"),
            new DisclosureInput(request.Disclosures.OwnerHolds, request.Disclosures.Model, [.. request.Disclosures.ToolsUsed ?? []]),
            request.Speculative);
    }

    /// <summary>A decimal string with at most six decimal places, as metric targets and learning deltas are sent.</summary>
    public MetricValue? Metric(string? value, string path)
    {
        if (MetricValue.TryParse(value, out MetricValue metric))
        {
            return metric;
        }

        Fail(path, "Send a decimal string with at most six decimal places.");
        return null;
    }

    /// <summary>IDs of one node type; a null list is empty.</summary>
    public ImmutableArray<QxId> Ids(IReadOnlyList<string>? values, string path, NodeType type) =>
        [.. (values ?? []).Select((v, i) => Id(v, $"{path}[{i}]", type))];

    public Retro? Retrospective(RetrospectiveRequest? request)
    {
        if (request is null)
        {
            return Missing<Retro?>("body");
        }

        VersionRef thesis = Version(request.Thesis, "thesis", NodeType.Thesis);
        ImmutableArray<QxId> tested = Ids(request.TestedClaims, "tested_claims", NodeType.Claim);
        ImmutableArray<QxId> proposed = Ids(request.ProposedLearnings, "proposed_learnings", NodeType.Learning);
        ImmutableArray<AttributionShare>.Builder attribution = ImmutableArray.CreateBuilder<AttributionShare>();
        for (int i = 0; i < (request.Attribution?.Count ?? 0); i++)
        {
            AttributionDto? share = request.Attribution![i];
            if (share is null)
            {
                // Kept for the command's validator, which reports null entries as a field error.
                attribution.Add(null!);
            }
            else if (share.ShareBps is < 0 or > Share.MaxBasisPoints)
            {
                Fail($"attribution[{i}].share_bps", $"Send a share from 0 to {Share.MaxBasisPoints} basis points.");
            }
            else
            {
                attribution.Add(new AttributionShare(share.Factor, new Share(share.ShareBps)));
            }
        }

        return new Retro(thesis, tested, attribution.ToImmutable(), request.DecisionQuality, request.OutcomeQuality, [.. request.BiasChecks ?? []], request.Body, proposed, Evidence(request.Evidence));
    }

    public static WriteResponse Response(WriteReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return new WriteResponse(receipt.Node.ToString(), receipt.Version, receipt.Hash.Value, receipt.AcceptedAt, receipt.Replayed, [.. receipt.Children.Select(c => c.ToString())]);
    }

    public static AttestationResponse Response(AttestationRecorded recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        return new AttestationResponse(recorded.Claim.ToString(), recorded.Action, recorded.Created, recorded.AttestedAt, recorded.Corrections, recorded.WithdrawnAt);
    }

    public static AttestationResponse Response(VerificationRecorded recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        return new AttestationResponse(recorded.Claim.ToString(), AttestAction.Verify, recorded.Created, recorded.ReportedAt, 0, null);
    }

    /// <summary>The report of an attestation; null for a withdrawal, which takes none.</summary>
    public AttestationInput? Attestation(AttestRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Action == AttestAction.Withdraw)
        {
            if (request is not { Stance: null, ObservedValue: null, ObservedAt: null, Source: null, Unit: null, Range: null })
            {
                Fail("action", "Send only claim_id and action to withdraw.");
            }

            return null;
        }

        AttestationStance stance = request.Stance ?? Missing<AttestationStance>("stance");
        string value = request.ObservedValue ?? Missing<string>("observed_value");
        DateTimeOffset at = request.ObservedAt ?? Missing<DateTimeOffset>("observed_at");
        return request.Source is not { } source
            ? Missing<AttestationInput?>("source")
            : new AttestationInput(
                stance,
                value,
                at,
                request.Unit,
                source.Kind,
                source.Ref,
                source.RetrievedAt,
                request.Range is { } range ? new AttestationRangeInput(range.High, range.Low, range.From, range.To) : null);
    }

    private T Missing<T>(string path)
    {
        Fail(path, "This field is required.");
        return default!;
    }
}
