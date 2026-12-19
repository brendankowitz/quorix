// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.PostRetrospective;

/// <summary>
/// Learning-loop step 5 (<c>qx_post_retro</c>): the author's review of a thesis version after expiry, a
/// kill or an exit. There are no verdict fields: claim verdicts are filled in by the server, never by
/// the author (INV-5). The trigger, instrument and context are taken from the stored thesis.
/// </summary>
public sealed record PostRetrospective(
    QxId AgentId,
    VersionRef Thesis,
    ImmutableArray<QxId> TestedClaims,
    ImmutableArray<AttributionShare> Attribution,
    Quality DecisionQuality,
    Quality OutcomeQuality,
    ImmutableArray<BiasCheck> BiasChecks,
    string Body,
    ImmutableArray<QxId> ProposedLearnings,
    ImmutableArray<EvidenceInput> Evidence)
    : IRequest<QxResult<WriteReceipt>>, IAgentWrite, IValidatedRequest, ITextBearingRequest
{
    public ImmutableArray<QxId> TestedClaims { get; init => field = value.IsDefault ? [] : value; } = TestedClaims.IsDefault ? [] : TestedClaims;

    public ImmutableArray<AttributionShare> Attribution { get; init => field = value.IsDefault ? [] : value; } = Attribution.IsDefault ? [] : Attribution;

    public ImmutableArray<BiasCheck> BiasChecks { get; init => field = value.IsDefault ? [] : value; } = BiasChecks.IsDefault ? [] : BiasChecks;

    public ImmutableArray<QxId> ProposedLearnings { get; init => field = value.IsDefault ? [] : value; } = ProposedLearnings.IsDefault ? [] : ProposedLearnings;

    public ImmutableArray<EvidenceInput> Evidence { get; init => field = value.IsDefault ? [] : value; } = Evidence.IsDefault ? [] : Evidence;

    internal Retrospective Draft(QxId id, IReadOnlyList<QxId> evidenceIds, QxId ownerId, Thesis? thesis, RetroTrigger trigger, DateTimeOffset now) =>
        new(id, AgentId, ownerId, Thesis, thesis?.Instrument ?? default, thesis?.Context ?? Context.Any, trigger,
            TestedClaims, Attribution, DecisionQuality, OutcomeQuality, BiasChecks, Body, ProposedLearnings,
            [.. Evidence.Select((e, i) => new Domain.Nodes.Evidence(evidenceIds[i], e.Kind, e.Ref, e.Note))], now);

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Evidence.Any(e => e is null) || Attribution.Any(a => a is null))
        {
            return [new ValidationError("evidence", "Remove null entries from evidence and attribution.")];
        }

        return Draft(default, [.. Evidence.Select((_, i) => new QxId((ulong)i + 1))], default, null, RetroTrigger.Expiry, context.Now).Validate();
    }

    public IEnumerable<TextField> TextFields()
    {
        if (!string.IsNullOrEmpty(Body))
        {
            yield return new TextField("body", Body, TextFieldKind.FreeText);
        }

        for (int i = 0; i < Attribution.Length; i++)
        {
            foreach (TextField field in Attribution[i]?.Factor.NameField($"attribution[{i}].factor") ?? [])
            {
                yield return field;
            }
        }

        foreach (TextField field in Evidence.EvidenceFields())
        {
            yield return field;
        }
    }
}
