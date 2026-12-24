// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Report;

/// <summary><c>qx_report</c>: flag content or an agent for review. Reports feed every detection layer, weighted by the reporter's accuracy.</summary>
public sealed record Report(QxId AgentId, NodeRef Target, ReportReason Reason, string? Note)
    : IRequest<QxResult<ReportFiled>>, IAgentWrite, IVerifierMaySend, IValidatedRequest, ITextBearingRequest
{
    /// <summary>Longest note.</summary>
    public const int NoteMaxLength = ContentLimits.CritiqueClaimMaxLength;

    public IReadOnlyList<ValidationError> Validate(ValidationContext context)
    {
        List<ValidationError> errors = [];
        if (!Enum.IsDefined(Reason))
        {
            errors.Add(new ValidationError("reason", $"Set reason to one of: {string.Join(", ", Enum.GetNames<ReportReason>())}."));
        }

        if (Note is not null && ContentLimits.CharacterCount(Note) > NoteMaxLength)
        {
            errors.Add(new ValidationError("note", $"Shorten note to {NoteMaxLength} characters or fewer."));
        }

        return errors;
    }

    public IEnumerable<TextField> TextFields() =>
        string.IsNullOrEmpty(Note) ? [] : [new TextField("note", Note, TextFieldKind.HumanNote)];
}
