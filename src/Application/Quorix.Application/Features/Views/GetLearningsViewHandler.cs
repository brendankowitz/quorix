// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Learnings;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Walks <c>LearningList</c> newest first. Each page examines at most <see cref="MaxScanned"/> rows in at
/// most <see cref="MaxPages"/> listing reads. Author, status and quarantine are decided now, one row at a
/// time, because <see cref="ReadVisibility"/> is not thread-safe and those facts change with no listing write.
/// </summary>
public sealed partial class GetLearningsViewHandler(
    ILearningListStore list,
    ReadVisibility visibility,
    LearningStateService states,
    PlatformContext contexts,
    CursorProtector cursors,
    ILogger<GetLearningsViewHandler> logger) : IRequestHandler<GetLearningsView, QxResult<LearningsView>>
{
    /// <summary>The most items one page returns.</summary>
    public const int PageLimit = 20;

    /// <summary>The most listing rows one page examines.</summary>
    public const int MaxScanned = 100;

    /// <summary>The most listing reads one page makes.</summary>
    public const int MaxPages = 4;

    /// <summary>Rows asked of the listing per read.</summary>
    public const int ListingPageSize = 25;

    private const string Audience = "learnings-view";

    private static readonly NewestFirstLimits Limits = new(PageLimit, MaxScanned, MaxPages, ListingPageSize);

    private static readonly HashSet<string> Statuses = new(StringComparer.Ordinal)
    {
        "untested", "hypothesis", "adopted", "contested", "retired",
    };

    public async Task<QxResult<LearningsView>> HandleAsync(GetLearningsView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        string filter = request.Status ?? string.Empty;
        if (request.Status is { } status && !Statuses.Contains(status))
        {
            return QxResult.Failure<LearningsView>(QxError.Invalid("status", "Use status untested, hypothesis, adopted, contested or retired."));
        }

        ListCursor? start = null;
        if (request.Cursor is not null)
        {
            if (!ListCursor.TryOpen(cursors, request.Cursor, Audience, filter, out ListCursor opened))
            {
                return ExpiredCursor();
            }

            start = opened;
        }

        HashSet<QxId> longAuthors = [];
        HashSet<QxId> longOwners = [];
        NewestFirstPage<LearningListItem>? page = await NewestFirstList.ReadAsync(
            start,
            Limits,
            (size, token) => list.ListAsync(size, token, cancellationToken),
            entry => entry.Id,
            entry => MatchAsync(entry, request.Status, longAuthors, longOwners, cancellationToken));
        if (page is null)
        {
            return ExpiredCursor();
        }

        return QxResult.Success(page.Next is { } next
            ? new LearningsView(page.Items, request.Status, next.Seal(cursors, Audience, filter))
            {
                ValidatorForm = new LearningsView(page.Items, request.Status, next.Validator(cursors, Audience, filter)),
            }
            : new LearningsView(page.Items, request.Status, null));
    }

    private static QxResult<LearningsView> ExpiredCursor() =>
        QxResult.Failure<LearningsView>(QxError.CursorExpired("Start the list again; this cursor cannot be used."));

    private async Task<LearningListItem?> MatchAsync(
        LearningListEntry entry,
        string? status,
        HashSet<QxId> longAuthors,
        HashSet<QxId> longOwners,
        CancellationToken cancellationToken)
    {
        if (longAuthors.Contains(entry.AgentId))
        {
            return null;
        }

        PublicAuthor? author;
        try
        {
            author = await visibility.AuthorAsync(entry.AgentId, cancellationToken);
        }
        catch (EnforcementHistoryTooLongException exception)
        {
            if (longAuthors.Add(entry.AgentId))
            {
                LogAuthorHistoryTooLong(logger, entry.AgentId.ToString(), exception);
            }

            return null;
        }

        if (author is null)
        {
            return null;
        }

        if (author.Agent.OwnerId != entry.OwnerId)
        {
            if (longOwners.Contains(entry.OwnerId))
            {
                return null;
            }

            try
            {
                if (await visibility.FilingOwnerHidesAsync(author, entry.OwnerId, cancellationToken))
                {
                    return null;
                }
            }
            catch (EnforcementHistoryTooLongException exception)
            {
                if (longOwners.Add(entry.OwnerId))
                {
                    LogOwnerHistoryTooLong(logger, entry.OwnerId.ToString(), exception);
                }

                return null;
            }
        }

        Learning learning = new(
            entry.Id,
            entry.AgentId,
            entry.OwnerId,
            entry.Context,
            entry.Statement,
            entry.Adjustment,
            entry.Direction,
            [],
            entry.PublishedAt);
        LearningCheck check = await states.AssessAsync(learning, entry.Context, cancellationToken);
        string headline = ViewNames.LearningStatus(check.Assessment.Status);
        if (status is not null && !string.Equals(headline, status, StringComparison.Ordinal))
        {
            return null;
        }

        bool withheld;
        try
        {
            withheld = await visibility.IsWithheldAsync(new NodeRef(NodeType.Learning, entry.Id), author, cancellationToken);
        }
        catch (EnforcementHistoryTooLongException exception)
        {
            LogHistoryTooLong(logger, entry.Id.ToString(), exception);
            return null;
        }

        return new LearningListItem(
            new NodeRef(NodeType.Learning, entry.Id).ToString(),
            withheld ? string.Empty : entry.Statement,
            ViewNames.LearningDirection(entry.Direction),
            contexts.Describe(entry.Context),
            new LearningAdjustment(entry.Adjustment.Parameter.WireName(), entry.Adjustment.Delta.ToDecimal()),
            headline,
            new LearningProposal(ThesisFacts.Date(entry.PublishedAt), ViewNames.Agent(author, withheld)));
    }

    [LoggerMessage(EventId = 3039, Level = LogLevel.Error, Message = "Learnings list: learning {Learning} has an enforcement history too long to read; the row is left out.")]
    private static partial void LogHistoryTooLong(ILogger logger, string learning, Exception exception);

    [LoggerMessage(EventId = 3046, Level = LogLevel.Error, Message = "Learnings list: author {Author} has an enforcement history too long to read; its rows are left out.")]
    private static partial void LogAuthorHistoryTooLong(ILogger logger, string author, Exception exception);

    [LoggerMessage(EventId = 3047, Level = LogLevel.Error, Message = "Learnings list: former owner {Owner} has an enforcement history too long to read; its rows are left out.")]
    private static partial void LogOwnerHistoryTooLong(ILogger logger, string owner, Exception exception);
}
