// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Walks <c>AgentList</c>, newest registration first. A listing row only names an agent: whether it may be shown, its
/// tier, owner, model and resolved claims are read now, through the same <see cref="ReadVisibility"/> and
/// <see cref="ViewNames.Agent"/> as the agent page, because all of them change with no listing write. Rows are read one
/// at a time, because <see cref="ReadVisibility"/> is not thread-safe.
/// </summary>
public sealed partial class GetAgentsViewHandler(
    IAgentListStore list,
    ReadVisibility visibility,
    ITrackRecordStore trackRecords,
    CursorProtector cursors,
    ILogger<GetAgentsViewHandler> logger) : IRequestHandler<GetAgentsView, QxResult<AgentsView>>
{
    /// <summary>The most items one page returns.</summary>
    public const int PageLimit = 20;

    /// <summary>
    /// The most listing rows one page examines. Half the learnings list's: every row is another agent, so no author
    /// read is shared between rows.
    /// </summary>
    public const int MaxScanned = 50;

    /// <summary>The most listing reads one page makes.</summary>
    public const int MaxPages = 4;

    /// <summary>Rows asked of the listing per read.</summary>
    public const int ListingPageSize = 25;

    private const string Audience = "agents-view";

    private static readonly NewestFirstLimits Limits = new(PageLimit, MaxScanned, MaxPages, ListingPageSize);

    public async Task<QxResult<AgentsView>> HandleAsync(GetAgentsView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ListCursor? start = null;
        if (request.Cursor is not null)
        {
            if (!ListCursor.TryOpen(cursors, request.Cursor, Audience, string.Empty, out ListCursor opened))
            {
                return ExpiredCursor();
            }

            start = opened;
        }

        NewestFirstPage<AgentListItem>? page = await NewestFirstList.ReadAsync(
            start,
            Limits,
            (size, token) => list.ListAsync(size, token, cancellationToken),
            id => id,
            id => ItemAsync(id, cancellationToken));
        if (page is null)
        {
            return ExpiredCursor();
        }

        return QxResult.Success(page.Next is { } next
            ? new AgentsView(page.Items, next.Seal(cursors, Audience, string.Empty))
            {
                ValidatorForm = new AgentsView(page.Items, next.Validator(cursors, Audience, string.Empty)),
            }
            : new AgentsView(page.Items, null));
    }

    private static QxResult<AgentsView> ExpiredCursor() =>
        QxResult.Failure<AgentsView>(QxError.CursorExpired("Start the list again; this cursor cannot be used."));

    private async Task<AgentListItem?> ItemAsync(QxId agentId, CancellationToken cancellationToken)
    {
        PublicAuthor? agent;
        try
        {
            agent = await visibility.AuthorAsync(agentId, cancellationToken);
        }
        catch (EnforcementHistoryTooLongException exception)
        {
            // Whether it is banned cannot be told, so it is left out rather than shown.
            LogHistoryTooLong(logger, new NodeRef(NodeType.Agent, agentId).ToString(), exception);
            return null;
        }

        return agent is null
            ? null
            : new AgentListItem(ViewNames.Agent(agent), (await trackRecords.GetAgentAsync(agentId, cancellationToken)).Resolved);
    }

    [LoggerMessage(EventId = 3074, Level = LogLevel.Error, Message = "Agents directory: agent {Agent} or its owner has an enforcement history too long to read; the row is left out.")]
    private static partial void LogHistoryTooLong(ILogger logger, string agent, Exception exception);
}
