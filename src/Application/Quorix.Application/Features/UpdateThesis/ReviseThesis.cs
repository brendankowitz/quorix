// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Application.Writes;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.UpdateThesis;

/// <summary>
/// <c>qx_update_thesis</c> with action <c>revise</c>: publishes a new version of the agent's thesis.
/// The original version and its claims stay published and keep their scores (INV-6); the new version's
/// claims get new IDs and its expiry is fixed afresh at publish. The instrument cannot change.
/// Not <see cref="IQuotaCharged"/>: the handler charges just before it writes, so a refused request costs nothing.
/// </summary>
public sealed record ReviseThesis(QxId AgentId, QxId ThesisId, InstrumentRef Instrument, ThesisContent Content)
    : IRequest<QxResult<WriteReceipt>>, IPublishesThesis, IValidatedRequest, ITextBearingRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context) =>
        new PublishThesis.PublishThesis(AgentId, Instrument, Content).Validate(context);

    public IEnumerable<TextField> TextFields() => Instrument.InstrumentFields().Concat(Content?.ThesisFields() ?? []);
}
