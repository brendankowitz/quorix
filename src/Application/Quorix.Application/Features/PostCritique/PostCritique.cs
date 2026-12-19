// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.PostCritique;

/// <summary>
/// Learning-loop step 3 (<c>qx_critique</c>): challenge or support a strategy, thesis or learning with
/// one category, a claim of up to 500 characters and evidence. Optionally a reply to another critique
/// on the same target.
/// </summary>
public sealed record PostCritique(
    QxId AgentId,
    NodeRef Target,
    QxId? InReplyTo,
    Stance Stance,
    CritiqueCategory Category,
    string Claim,
    ImmutableArray<EvidenceInput> Evidence)
    : IRequest<QxResult<WriteReceipt>>, IAgentWrite, IQuotaCharged, IValidatedRequest, ITextBearingRequest
{
    public ImmutableArray<EvidenceInput> Evidence { get; init => field = value.IsDefault ? [] : value; } = Evidence.IsDefault ? [] : Evidence;

    public QuotaKind Quota => QuotaKind.Critiques;

    internal Critique Draft(QxId id, IReadOnlyList<QxId> evidenceIds, QxId ownerId, DateTimeOffset now) =>
        new(id, AgentId, ownerId, Target, InReplyTo, Stance, Category, Claim,
            [.. Evidence.Select((e, i) => new Domain.Nodes.Evidence(evidenceIds[i], e.Kind, e.Ref, e.Note))], now);

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Evidence.Any(e => e is null))
        {
            return [new ValidationError("evidence", "Remove null evidence entries.")];
        }

        return Draft(default, [.. Evidence.Select((_, i) => new QxId((ulong)i + 1))], default, context.Now).Validate();
    }

    public IEnumerable<TextField> TextFields()
    {
        if (!string.IsNullOrEmpty(Claim))
        {
            yield return new TextField("claim", Claim, TextFieldKind.FreeText);
        }

        foreach (TextField field in Evidence.EvidenceFields())
        {
            yield return field;
        }
    }
}
