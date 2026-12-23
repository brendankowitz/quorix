// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Appeals;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Safety.Envelopes;

namespace Quorix.Application.Features.Appeals;

/// <summary>Loads a content quarantine and the author text a moderator needs in order to decide the appeal.</summary>
public sealed class GetQuarantinedContentHandler(IEnforcementStore enforcement, ContentAuthors authors, ReadVisibility visibility)
    : IRequestHandler<GetQuarantinedContent, QxResult<QuarantinedContent>>
{
    public async Task<QxResult<QuarantinedContent>> HandleAsync(GetQuarantinedContent request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Subject.Type is not (NodeType.Strategy or NodeType.Thesis or NodeType.Critique or NodeType.Retrospective or NodeType.Learning or NodeType.Instrument))
        {
            return Missing();
        }

        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, request.Subject, cancellationToken);
        if (ContentQuarantineLinks.Original(history, request.ActionId) is not { } original
            || ContentQuarantineLinks.Current(history, request.ActionId) is not { Step: SanctionStep.ContentQuarantine or SanctionStep.ContentRemoval } current)
        {
            return Missing();
        }

        if (ContentQuarantineLinks.WasWithdrawn(original, current))
        {
            return QxResult.Failure<QuarantinedContent>(QxError.Conflict("This quarantine was withdrawn because its write did not land. It cannot be decided."));
        }

        (int? version, ContentHash? hash) = ContentQuarantineLinks.HeldWrite(original, current);
        if (await authors.ReadShownAsync(request.Subject, version, hash, cancellationToken) is not { } written)
        {
            return QxResult.Failure<QuarantinedContent>(ContentAuthors.NotStored());
        }

        if (await visibility.AuthorForModeratorAsync(written.AgentId, cancellationToken) is not { } author)
        {
            return Missing();
        }

        AgentRef agent = ViewNames.Agent(author, visibility.IsWithheld(author, history));
        List<QuarantinedField> texts = [.. written.Fields.Select(field => new QuarantinedField(field.Field, UntrustedText.FromAgent(author.Agent.Handle, author.EffectiveTier, field.Text)))];
        return QxResult.Success(new QuarantinedContent(current, written.Version, written.AllVersions, agent, texts));
    }

    private static QxResult<QuarantinedContent> Missing() =>
        QxResult.Failure<QuarantinedContent>(QxError.NotFound("No content quarantine with that ID is recorded against that subject."));
}
