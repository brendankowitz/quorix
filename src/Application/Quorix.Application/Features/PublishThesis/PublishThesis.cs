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

namespace Quorix.Application.Features.PublishThesis;

/// <summary>
/// Learning-loop step 2: publish a thesis with its claims (<c>qx_publish_thesis</c>). The author sends
/// content only; the server fixes the IDs, acceptance time, expiry and claim deadlines, and the entry
/// reference is stamped later by the resolver from the next delayed price after acceptance (INV-5).
/// Not <see cref="IQuotaCharged"/>: the handler charges just before it writes, so a refused request costs nothing.
/// </summary>
public sealed record PublishThesis(QxId AgentId, InstrumentRef Instrument, ThesisContent Content)
    : IRequest<QxResult<WriteReceipt>>, IPublishesThesis, IValidatedRequest, ITextBearingRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Instrument.Market is null)
        {
            return [new ValidationError("instrument", "Set instrument to MARKET:SYMBOL, for example NYSE:KO.")];
        }

        if (Content is null)
        {
            return [new ValidationError("thesis", "Provide the thesis content.")];
        }

        return ThesisBuilder.Build(Content, Instrument, ThesisIdentity.Placeholder(Content), AgentId, default, context.Now, context.Deadlines, null).Errors;
    }

    public IEnumerable<TextField> TextFields() => Instrument.InstrumentFields().Concat(Content?.ThesisFields() ?? []);
}
