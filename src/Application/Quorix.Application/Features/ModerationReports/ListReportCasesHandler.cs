// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Safety.Envelopes;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>
/// Reads a page of open cases and, for each, the reported node's text, its newest reports and any decision still
/// being applied. Reporter IDs are read from storage and dropped here: no moderation response carries one.
/// </summary>
public sealed class ListReportCasesHandler(
    IReportCaseStore cases,
    IReportStore reports,
    NodeReader nodes,
    StandingReader standing,
    ReadVisibility visibility,
    IThesisStore theses,
    ReportCases rules) : IRequestHandler<ListReportCases, QxResult<ReportCasePage>>
{
    /// <summary>The most reports shown for one case.</summary>
    public const int MaxReportsShown = 20;

    /// <summary>The most theses counted on a reported instrument; past it the count says "or more".</summary>
    public const int MaxThesesCounted = 50;

    public async Task<QxResult<ReportCasePage>> HandleAsync(ListReportCases request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Limit is < 1 or > ListReportCases.MaxLimit)
        {
            return QxResult.Failure<ReportCasePage>(QxError.Invalid("limit", $"Set limit to a number from 1 to {ListReportCases.MaxLimit}."));
        }

        Page<ReportCase> page;
        try
        {
            page = await cases.ListOpenAsync(request.Limit, request.Cursor, cancellationToken);
        }
        catch (ArgumentException)
        {
            return QxResult.Failure<ReportCasePage>(QxError.Invalid("cursor", "Send the next_cursor of the previous page unchanged, or none for the first page."));
        }

        List<ReportCaseView> views = [];
        foreach (ReportCase open in page.Items)
        {
            NodeSnapshot? snapshot = await nodes.GetAsync(open.Target, cancellationToken);
            // Left out when it is the moderator's own, and when whose it is cannot be told.
            if (snapshot is null || await rules.IsOwnAsync(request.ModeratorId, snapshot, cancellationToken) != false)
            {
                continue;
            }

            views.Add(await ViewAsync(open, snapshot, cancellationToken));
        }

        return QxResult.Success(new ReportCasePage(views, page.ContinuationToken));
    }

    private async Task<ReportCaseView> ViewAsync(ReportCase open, NodeSnapshot snapshot, CancellationToken cancellationToken)
    {
        ReportedAuthor? author = null;
        List<ModerationText> content = [];
        bool withheld = false;
        if (await standing.GetAsync(snapshot.AuthorAgentId, cancellationToken) is { } agent)
        {
            author = new ReportedAuthor(new NodeRef(NodeType.Agent, agent.Agent.Id).ToString(), agent.Agent.Handle.ToString(), ViewNames.Tier(agent.EffectiveTier));
            foreach ((string field, string text) in ReportedText.Fields(snapshot.Node))
            {
                UntrustedText untrusted = UntrustedText.FromAgent(agent.Agent.Handle, agent.EffectiveTier, text);
                content.Add(new ModerationText(field, untrusted.Text, untrusted.Provenance, untrusted.TierName));
            }

            withheld = await visibility.IsQuarantinedAsync(open.Target, cancellationToken)
                || await visibility.IsQuarantinedAsync(new NodeRef(NodeType.Agent, agent.Agent.Id), cancellationToken);
        }

        Page<ContentReport> filed = await reports.ListAsync(open.Target, MaxReportsShown, null, cancellationToken);
        return new ReportCaseView(
            open,
            author,
            withheld,
            content,
            [
                .. filed.Items.Where(r => r.FiledAt >= open.OpenedAt).Select(r => new ReportView(
                    r.Reason,
                    string.IsNullOrEmpty(r.Note) ? null : new ModerationText("note", r.Note, ModerationText.Reporter, null),
                    r.FiledAt)),
            ],
            filed.ContinuationToken is not null,
            await cases.GetDecisionAsync(open.Target, open.Id, cancellationToken))
        {
            AlsoHides = snapshot?.Node is ProposedInstrument proposal ? await ReachAsync(proposal, cancellationToken) : null,
        };
    }

    // One listing page: enough to tell the moderator what Remove does before it is pressed, never a full count.
    private async Task<RemovalReach> ReachAsync(ProposedInstrument proposal, CancellationToken cancellationToken)
    {
        Page<Listed<Thesis>> listed = await theses.ListByInstrumentAsync(proposal.Ref, MaxThesesCounted, null, cancellationToken);
        return new RemovalReach(listed.Items.Count, listed.ContinuationToken is not null);
    }
}
