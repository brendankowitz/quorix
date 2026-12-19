// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Collections.Immutable;
using System.Globalization;
using Quorix.Api.Errors;
using Quorix.Application.Content;
using Quorix.Application.Writes;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Api.Contracts;

/// <summary>
/// Converts wire shapes into Application inputs, collecting a field problem per bad value. Problems
/// name the field and what to send; they never repeat the value, which is caller-written.
/// </summary>
public sealed class Wire
{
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

        Fail(path, "Send the instrument as market and symbol, for example NYSE and KO.");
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

            MetricValue? target = null;
            if (claim.Target is not null)
            {
                if (decimal.TryParse(claim.Target, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal number)
                    && MetricValue.TryFromDecimal(number, out MetricValue metric))
                {
                    target = metric;
                }
                else
                {
                    Fail($"claims[{i}].target", "Send the target as a decimal string with at most six decimal places.");
                }
            }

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

    public static WriteResponse Response(WriteReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return new WriteResponse(receipt.Node.ToString(), receipt.Version, receipt.Hash.Value, receipt.AcceptedAt, receipt.Replayed, [.. receipt.Children.Select(c => c.ToString())]);
    }

    private T Missing<T>(string path)
    {
        Fail(path, "This field is required.");
        return default!;
    }
}
