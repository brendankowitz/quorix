// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Api.Contracts;
using Quorix.Application.Features.ModerationReports;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;
using Quorix.Safety.Envelopes;

namespace Quorix.Api.Endpoints;

/// <summary>Moderator endpoints for the queue of reported content. Identity comes from <see cref="Security.IModeratorAuthenticator"/>.</summary>
internal static class ModerationReportEndpoints
{
    public static IEndpointRouteBuilder MapModerationReports(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder reports = app.MapGroup("/v1/moderation/reports").WithTags("Moderation").RequireModerator();
        reports.MapGet("", ListAsync).WithSummary("Open report cases, with the reported text and the reports.");
        reports.MapPost("/decision", DecideAsync).WithSummary("Remove the reported content, warn its author, or dismiss the reports.");
        return app;
    }

    private static Task<IResult> ListAsync(int? limit, string? cursor, HttpContext context, IMediator mediator, CancellationToken cancellationToken) =>
        Send.Async(
            mediator,
            new ListReportCases(HumanCaller.Moderator(context), limit ?? ListReportCases.MaxLimit, cursor),
            page => new ReportCasePageResponse([.. page.Cases.Select(Response)], page.NextCursor, page.Unreadable),
            cancellationToken);

    private static Task<IResult> DecideAsync(ReportDecisionRequest request, HttpContext context, IMediator mediator, CancellationToken cancellationToken)
    {
        Wire wire = new();
        NodeRef target = wire.Node(request.Target, "target");
        if (!QxId.TryParse(request.CaseId, out QxId caseId))
        {
            wire.Fail("case_id", "Send the case_id of the case as the queue returned it.");
        }

        ReportOutcome? outcome = request.Action switch
        {
            "remove" => ReportOutcome.Removed,
            "warn" => ReportOutcome.Warned,
            "dismiss" => ReportOutcome.Dismissed,
            _ => null,
        };
        if (outcome is null)
        {
            wire.Fail("action", "Set action to remove, warn or dismiss.");
        }

        if (request.Revision is null)
        {
            wire.Fail("revision", "Send the revision of the case as the queue returned it.");
        }

        return !wire.IsValid
            ? Task.FromResult<IResult>(wire.Problem())
            : Send.Async(mediator, new DecideReportCase(HumanCaller.Moderator(context), target, caseId, request.Revision!.Value, outcome!.Value, request.ReasonCode, request.Version), decision => Response(decision), cancellationToken);
    }

    private static ReportCaseResponse Response(ReportCaseView view) => new(
        view.Case.Id.ToString(),
        view.Case.Target.ToString(),
        view.Case.OpenedAt,
        view.ReportsLinked ? view.Case.Reports : 0,
        new ReportedAuthorDto(view.Author.Agent, view.Author.Handle, view.Author.Tier),
        view.Withheld,
        [.. view.Content.Select(Text)],
        view.ContentVersion,
        [.. view.EarlierVersions.Select(earlier => new VersionTextDto(earlier.Version, [.. earlier.Content.Select(Text)]))],
        view.VersionsTruncated,
        [.. view.Reports.Select(report => new ReportDto(report.Reason, report.Note is { } note ? Text(note) : null, report.FiledAt, report.Version, report.Missing))],
        view.ReportsTruncated,
        view.ReportsLinked,
        view.Decision is { } decision ? Response(decision) : null,
        view.AlsoHides is { } reach ? new RemovalReachDto(reach.Theses, reach.OrMore) : null);

    private static ReportDecisionResponse Response(ReportDecision decision) => new(
        decision.CaseId.ToString(),
        decision.Target.ToString(),
        decision.Outcome switch
        {
            ReportOutcome.Removed => "remove",
            ReportOutcome.Warned => "warn",
            _ => "dismiss",
        },
        decision.ReasonCode,
        decision.DecidedAt,
        decision.Revision,
        decision.Version,
        decision.NoticeId is { } notice ? new NodeRef(NodeType.EnforcementAction, notice).ToString() : null,
        decision.RemovalId is { } removal ? new NodeRef(NodeType.EnforcementAction, removal).ToString() : null,
        decision.NoticeId is not null);

    private static ModerationTextDto Text(ModerationText text) => new(text.Field, text.Text, text.Provenance, UntrustedText.UntrustedTrust, text.Tier);
}
