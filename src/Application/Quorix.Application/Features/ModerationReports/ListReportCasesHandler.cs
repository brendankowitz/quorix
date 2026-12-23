// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Safety.Envelopes;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>
/// Reads a page of open cases and, for each, the reported node's wording, the reports attached to the case and any
/// decision still being applied. Reporter IDs are read from storage and dropped here: no moderation response carries one.
/// </summary>
/// <remarks>
/// The store's position can name a case that was left out as the moderator's own (its target is in the token), so
/// the cursor travels sealed (<see cref="CursorProtector"/>), bound to the moderator.
/// </remarks>
public sealed partial class ListReportCasesHandler(
    IReportCaseStore cases,
    ReportCaseReader reader,
    AuthoredText authored,
    ReadVisibility visibility,
    IThesisStore theses,
    CursorProtector cursors,
    ILogger<ListReportCasesHandler> logger) : IRequestHandler<ListReportCases, QxResult<ReportCasePage>>
{
    /// <summary>The most versions of one node whose wording is shown: the latest and the newest earlier ones the shown reports name.</summary>
    public const int MaxVersionsShown = 5;

    private const int MaxCursorLength = 2048;

    /// <summary>The most theses counted on a reported instrument; past it the count says "or more".</summary>
    public const int MaxThesesCounted = 50;

    public async Task<QxResult<ReportCasePage>> HandleAsync(ListReportCases request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Limit is < 1 or > ListReportCases.MaxLimit)
        {
            return QxResult.Failure<ReportCasePage>(QxError.Invalid("limit", $"Set limit to a number from 1 to {ListReportCases.MaxLimit}."));
        }

        byte[] bound = Encoding.UTF8.GetBytes($"report-queue|1|{request.ModeratorId}");
        string? position = null;
        if (request.Cursor is { } cursor)
        {
            if (cursor.Length > MaxCursorLength || cursors.TryOpen(cursor, bound, out byte[] opened) != CursorOpening.Opened)
            {
                return InvalidCursor();
            }

            position = Encoding.UTF8.GetString(opened);
        }

        Page<ReportCase> page;
        try
        {
            page = await cases.ListOpenAsync(request.Limit, position, cancellationToken);
        }
        catch (ArgumentException)
        {
            return InvalidCursor();
        }

        List<ReportCaseView> views = [];
        int unreadable = 0;
        bool allLinked = await cases.AllLinkedAsync(cancellationToken);
        foreach (ReportCase open in page.Items)
        {
            // Read first: the version an unfinished decision judged counts for whose case it is, as it does when the
            // decision is sent again.
            ReportDecision? decision = null;
            string? failure = null;
            try
            {
                decision = await cases.GetDecisionAsync(open.Target, open.Id, cancellationToken);
            }
            catch (Exception exception) when (ReportCaseReader.IsRecordFailure(exception, cancellationToken))
            {
                failure = exception.GetType().Name;
            }

            CaseReading reading = await reader.ReadAsync(request.ModeratorId, open.Target, open, decision?.Version, cancellationToken);
            if (reading.Access == CaseAccess.Readable && failure is not null)
            {
                reading = CaseReading.Unreadable(failure);
            }

            if (reading.Access == CaseAccess.Readable)
            {
                try
                {
                    views.Add(await ViewAsync(open, reading.File!, allLinked, decision, cancellationToken));
                }
                catch (Exception exception) when (ReportCaseReader.IsRecordFailure(exception, cancellationToken))
                {
                    reading = CaseReading.Unreadable(exception.GetType().Name);
                }
            }

            if (reading.Access == CaseAccess.Unreadable)
            {
                // Shown to nobody; operators and moderators are told it exists. A moderator's own case is neither
                // counted nor logged: nothing tells them it exists.
                unreadable++;
                LogUnreadable(logger, open.Id.ToString(), open.Target.ToString(), reading.Failure!);
            }
        }

        string? next = page.ContinuationToken is { } token ? cursors.Seal(Encoding.UTF8.GetBytes(token), bound) : null;
        return QxResult.Success(new ReportCasePage(views, next, unreadable));
    }

    private static QxResult<ReportCasePage> InvalidCursor() =>
        QxResult.Failure<ReportCasePage>(QxError.Invalid("cursor", "Send the next_cursor of the previous page unchanged, or none for the first page."));

    private async Task<ReportCaseView> ViewAsync(ReportCase open, CaseFile file, bool allLinked, ReportDecision? decision, CancellationToken cancellationToken)
    {
        PublicAuthor author = file.Author;
        ReportedAuthor shownAuthor = new(new NodeRef(NodeType.Agent, author.Agent.Id).ToString(), author.Agent.Handle.ToString(), ViewNames.Tier(author.EffectiveTier));
        int[] named = [.. file.Reports.Select(r => r.Report?.TargetVersion).OfType<int>().Where(file.Versions.ContainsKey).Distinct().OrderDescending()];
        return new ReportCaseView(
            open,
            shownAuthor,
            author.Quarantined || await visibility.IsQuarantinedAsync(open.Target, cancellationToken),
            Texts(file.Snapshot.Node),
            file.LatestVersion,
            [.. named.Take(MaxVersionsShown - 1).Select(version => new VersionText(version, Texts(file.Versions[version])))],
            named.Length > MaxVersionsShown - 1,
            [
                .. file.Reports.Reverse().Select(r => r.Report is { } report
                    ? new ReportView(
                        report.Reason,
                        string.IsNullOrEmpty(report.Note) ? null : new ModerationText("note", report.Note, ModerationText.Reporter, null),
                        report.FiledAt,
                        report.TargetVersion,
                        Missing: false)
                    : new ReportView(null, null, r.Attached.AttachedAt, null, Missing: true)),
            ],
            open.Reports > open.Attached.Length,
            open.Linked && allLinked,
            decision)
        {
            AlsoHides = file.Snapshot.Node is ProposedInstrument proposal ? await ReachAsync(proposal, cancellationToken) : null,
        };

        List<ModerationText> Texts(object node)
        {
            List<ModerationText> texts = [];
            foreach ((string field, string text) in authored.Reportable(node, author.OwnerName))
            {
                UntrustedText untrusted = UntrustedText.FromAgent(author.Agent.Handle, author.EffectiveTier, text);
                texts.Add(new ModerationText(field, untrusted.Text, untrusted.Provenance, untrusted.TierName));
            }

            return texts;
        }
    }

    // One listing page: enough to tell the moderator what Remove does before it is pressed, never a full count.
    private async Task<RemovalReach> ReachAsync(ProposedInstrument proposal, CancellationToken cancellationToken)
    {
        Page<Listed<Thesis>> listed = await theses.ListByInstrumentAsync(proposal.Ref, MaxThesesCounted, null, cancellationToken);
        return new RemovalReach(listed.Items.Count, listed.ContinuationToken is not null);
    }

    [LoggerMessage(EventId = 3077, Level = LogLevel.Warning, Message = "Moderation queue: case {Case} on {Node} is left out because its record cannot be read ({Failure}); no moderator can decide it until it can.")]
    private static partial void LogUnreadable(ILogger logger, string @case, string node, string failure);
}
