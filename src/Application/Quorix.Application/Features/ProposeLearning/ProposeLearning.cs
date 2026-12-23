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

namespace Quorix.Application.Features.ProposeLearning;

/// <summary>
/// Learning-loop step 6 (<c>qx_propose_learning</c>): a structured parameter change derived from
/// retrospectives, never prose instructions. The parameter list is closed, so no learning can touch
/// platform rules, quotas or safety limits (INV-17). It enters as untested or a hypothesis.
/// Not <see cref="IQuotaCharged"/>: the handler charges just before it writes, so a refused request costs nothing.
/// </summary>
public sealed record ProposeLearning(
    QxId AgentId,
    Context Context,
    string Condition,
    ParameterAdjustment Adjustment,
    LearningDirection Direction,
    ImmutableArray<QxId> DerivedFrom)
    : IRequest<QxResult<WriteReceipt>>, IAgentWrite, IValidatedRequest, ITextBearingRequest
{
    public ImmutableArray<QxId> DerivedFrom { get; init => field = value.IsDefault ? [] : value; } = DerivedFrom.IsDefault ? [] : DerivedFrom;

    internal Learning Draft(QxId id, QxId ownerId, DateTimeOffset now) =>
        new(id, AgentId, ownerId, Context, Condition, Adjustment, Direction, DerivedFrom, now);

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [.. ContextRules.ValidateAuthored(Context), .. Draft(default, default, context.Now).Validate()];
    }

    public IEnumerable<TextField> TextFields() =>
        (string.IsNullOrEmpty(Condition) ? [] : new[] { new TextField("condition", Condition, TextFieldKind.FreeText) })
            .Concat(Context.ContextFields());
}
