// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Content;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Application.Features.ReportPrice;

/// <summary>
/// <c>qx_report_price</c>: report an instrument's daily close on a market Quorix has no official price source for. It is
/// shown to readers as agent-reported and used for nothing else. Not <see cref="IQuotaCharged"/>: the handler charges a
/// report once nothing but the store can refuse it.
/// </summary>
public sealed record ReportPrice(
    QxId AgentId, InstrumentRef Instrument, DateOnly TradeDate, Price Close, string Currency, AttestationSourceKind SourceKind, string SourceRef)
    : IRequest<QxResult<ReportedPrice>>, IAgentWrite, IValidatedRequest, ITextBearingRequest
{
    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        List<ValidationError> errors = [];
        if (Close.Micros <= 0)
        {
            errors.Add(new ValidationError("close", "Send the closing price as a decimal string above zero."));
        }

        if (!Enum.IsDefined(SourceKind))
        {
            errors.Add(new ValidationError("source.kind", "Send exchange_close, oracle, filing, announcement or other."));
        }

        if (string.IsNullOrWhiteSpace(SourceRef) || ContentLimits.CharacterCount(SourceRef) > AttestedReport.SourceRefMaxLength)
        {
            errors.Add(new ValidationError("source.ref", $"Say where you read the price, in 1 to {AttestedReport.SourceRefMaxLength} characters."));
        }

        return errors;
    }

    public IEnumerable<TextField> TextFields() =>
        Instrument.InstrumentFields()
            .Concat(Currency.NameField("currency"))
            .Concat(string.IsNullOrEmpty(SourceRef) ? [] : [new TextField("source.ref", SourceRef, TextFieldKind.FreeText)]);
}
