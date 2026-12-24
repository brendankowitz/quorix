// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Appeals;
using Quorix.Application.Features.ModerationReports;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Appeals;

/// <summary>
/// Reads a page of <see cref="OpenAppeals"/> and checks each entry against its subject's enforcement history: only an
/// appeal that is still open is shown. An entry whose appeal is over is removed on the way.
/// </summary>
/// <remarks>
/// The store's position can name an appeal that was left out as the moderator's own, so the cursor travels sealed
/// (<see cref="CursorProtector"/>), bound to the moderator.
/// </remarks>
public sealed partial class ListOpenAppealsHandler(
    IJobCheckpointStore jobs,
    IEnforcementStore store,
    ReportCaseReader cases,
    ReadVisibility visibility,
    ContentAuthors authors,
    CursorProtector cursors,
    ILogger<ListOpenAppealsHandler> logger) : IRequestHandler<ListOpenAppeals, QxResult<OpenAppealPage>>
{
    private const int MaxCursorLength = 2048;

    public async Task<QxResult<OpenAppealPage>> HandleAsync(ListOpenAppeals request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Limit is < 1 or > ListOpenAppeals.MaxLimit)
        {
            return QxResult.Failure<OpenAppealPage>(QxError.Invalid("limit", $"Set limit to a number from 1 to {ListOpenAppeals.MaxLimit}."));
        }

        byte[] bound = Encoding.UTF8.GetBytes($"open-appeals|1|{request.ModeratorId}");
        string? position = null;
        if (request.Cursor is { } cursor)
        {
            if (cursor.Length > MaxCursorLength || cursors.TryOpen(cursor, bound, out byte[] opened) != CursorOpening.Opened)
            {
                return InvalidCursor();
            }

            position = Encoding.UTF8.GetString(opened);
        }

        Page<Versioned<JobObligation>> page;
        try
        {
            page = await jobs.ListObligationsAsync(OpenAppeals.Job, request.Limit, position, cancellationToken);
        }
        catch (ArgumentException)
        {
            return InvalidCursor();
        }

        List<OpenAppealView> views = [];
        int unreadable = 0;
        foreach (Versioned<JobObligation> entry in page.Items)
        {
            (OpenAppealView? view, string? failure) = await ReadAsync(request.ModeratorId, entry, cancellationToken);
            if (view is not null)
            {
                views.Add(view);
            }
            else if (failure is not null)
            {
                unreadable++;
                LogUnreadable(logger, entry.Value.Key, failure);
            }
        }

        string? next = page.ContinuationToken is { } token ? cursors.Seal(Encoding.UTF8.GetBytes(token), bound) : null;
        return QxResult.Success(new OpenAppealPage(views, next, unreadable));
    }

    private static QxResult<OpenAppealPage> InvalidCursor() =>
        QxResult.Failure<OpenAppealPage>(QxError.Invalid("cursor", "Send the next_cursor of the previous page unchanged, or none for the first page."));

    // The appeal, or what failed when its record cannot be read. Neither when there is nothing to show: it is not open,
    // or it is the moderator's own. A damaged one of their own can be counted when whose it is cannot be read either:
    // that tells them nothing, as only the owner files an appeal.
    private async Task<(OpenAppealView? View, string? Failure)> ReadAsync(QxId moderatorId, Versioned<JobObligation> entry, CancellationToken cancellationToken)
    {
        NodeRef? named = null;
        try
        {
            (QxId appealId, NodeRef subject) = OpenAppeals.Read(entry.Value);
            named = subject;
            IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(store, subject, cancellationToken);
            EnforcementAction? appeal = history.FirstOrDefault(a => a.Id == appealId);
            if (appeal is null)
            {
                // Kept: it can be on its way, or its request stopped halfway and the owner's retry or a repair completes it.
                return (null, null);
            }

            if (!OpenAppeals.IsOpen(history, appeal))
            {
                await jobs.SettleObligationAsync(OpenAppeals.Job, entry.Value.Key, entry.Version, cancellationToken);
                return (null, null);
            }

            visibility.Remember(subject, history);
            EnforcementAction original = ContentQuarantineLinks.Original(history, appealId)!;
            (int? version, ContentHash? hash) = ContentQuarantineLinks.HeldWrite(original, appeal);
            (CaseAccess access, string? failure) = await cases.AccessAsync(moderatorId, subject, version, cancellationToken);
            if (access != CaseAccess.Readable)
            {
                return (null, failure);
            }

            // Neither read nor decided while the quarantined write is not stored: it is still on its way, or it lost and the
            // quarantine is about to be withdrawn.
            return appeal.Step == SanctionStep.ContentQuarantine && !await authors.IsStoredAsync(subject, version, hash, cancellationToken)
                ? (null, null)
                : (new OpenAppealView(original.Id, appeal, appealId.Timestamp, appeal.ReviewerIds.Contains(moderatorId)), null);
        }
        catch (Exception exception) when (ReportCaseReader.IsRecordFailure(exception, cancellationToken))
        {
            bool own = named is { } subject && (await cases.AccessAsync(moderatorId, subject, judged: null, cancellationToken)).Access == CaseAccess.Own;
            return (null, own ? null : exception.GetType().Name);
        }
    }

    [LoggerMessage(EventId = 3109, Level = LogLevel.Warning, Message = "Open appeals: appeal {Appeal} is left out because its record cannot be read ({Failure}); no moderator can decide it until it can.")]
    private static partial void LogUnreadable(ILogger logger, string appeal, string failure);
}
