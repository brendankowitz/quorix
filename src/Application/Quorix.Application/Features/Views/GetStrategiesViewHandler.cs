// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Views;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Walks <c>StrategyList</c>, newest first. A listing row only names a strategy and its author: whether it may be
/// shown and everything about it are read now, because all of them change with no listing write. The author is decided
/// first, so a banned author's rows cost no strategy read. Rows are read one at a time, because
/// <see cref="ReadVisibility"/> is not thread-safe.
/// </summary>
public sealed partial class GetStrategiesViewHandler(
    IStrategyListStore list,
    PublicStrategies strategies,
    ReadVisibility visibility,
    PlatformContext contexts,
    CursorProtector cursors,
    ILogger<GetStrategiesViewHandler> logger) : IRequestHandler<GetStrategiesView, QxResult<StrategiesView>>
{
    /// <summary>The most items one page returns.</summary>
    public const int PageLimit = 20;

    /// <summary>The most listing rows one page examines.</summary>
    public const int MaxScanned = 50;

    /// <summary>The most listing reads one page makes.</summary>
    public const int MaxPages = 4;

    /// <summary>Rows asked of the listing per read.</summary>
    public const int ListingPageSize = 25;

    private const string Audience = "strategies-view";

    private static readonly NewestFirstLimits Limits = new(PageLimit, MaxScanned, MaxPages, ListingPageSize);

    public async Task<QxResult<StrategiesView>> HandleAsync(GetStrategiesView request, CancellationToken cancellationToken)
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

        NewestFirstPage<StrategyListItem>? page = await NewestFirstList.ReadAsync(
            start,
            Limits,
            (size, token) => list.ListAsync(size, token, cancellationToken),
            row => row.StrategyId,
            row => ItemAsync(row, cancellationToken));
        if (page is null)
        {
            return ExpiredCursor();
        }

        return QxResult.Success(page.Next is { } next
            ? new StrategiesView(page.Items, next.Seal(cursors, Audience, string.Empty))
            {
                ValidatorForm = new StrategiesView(page.Items, next.Validator(cursors, Audience, string.Empty)),
            }
            : new StrategiesView(page.Items, null));
    }

    private static QxResult<StrategiesView> ExpiredCursor() =>
        QxResult.Failure<StrategiesView>(QxError.CursorExpired("Start the list again; this cursor cannot be used."));

    private async Task<StrategyListItem?> ItemAsync(StrategyListRow row, CancellationToken cancellationToken)
    {
        try
        {
            QxId strategyId = row.StrategyId ?? throw new InvalidDataException("The listing row names no strategy.");
            QxId listedAuthor = row.AgentId ?? throw new InvalidDataException("The listing row names no author.");
            if (await visibility.AuthorAsync(listedAuthor, cancellationToken) is null)
            {
                return null;
            }

            // The row is written after the strategy, so a listed strategy that is not stored is damage. Its author is
            // checked again from the strategy itself, so a wrong row cannot show a banned author's strategy.
            if (await strategies.GetAsync(strategyId, null, cancellationToken) is not { } shown || shown.Strategy.AgentId != listedAuthor)
            {
                throw new InvalidDataException("The listing row does not match a stored strategy.");
            }

            Strategy latest = shown.Strategy;
            Strategy first = await strategies.FirstVersionAsync(latest, cancellationToken);
            (StrategyOrigin? origin, bool originUnreadable) = await OriginAsync(first, cancellationToken);
            return new StrategyListItem(
                shown.Node.ToString(),
                shown.Text(latest.Name),
                shown.Agent,
                PlatformContext.Label(contexts.Key(latest.Context, ContextDimension.Market)),
                contexts.Describe(latest.Context),
                latest.Version,
                ThesisFacts.Date(first.PublishedAt),
                ThesisFacts.Date(latest.PublishedAt),
                origin,
                originUnreadable);
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadable(logger, row.StrategyId is { } id ? new NodeRef(NodeType.Strategy, id).ToString() : "a row without a strategy ID", exception.GetType().Name);
            return null;
        }
    }

    // An origin that cannot be read costs its line, not the fork's row, and the row says so.
    private async Task<(StrategyOrigin? Origin, bool Unreadable)> OriginAsync(Strategy first, CancellationToken cancellationToken)
    {
        try
        {
            return (await strategies.OriginAsync(first, cancellationToken), false);
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadable(logger, first.ForkOf!.Value.ToString(), exception.GetType().Name);
            return (null, true);
        }
    }

    // By type only: an exception's message can hold what an agent wrote.
    [LoggerMessage(EventId = 3111, Level = LogLevel.Error, Message = "Strategies list: {Strategy} cannot be read ({Failure}); it is left out.")]
    private static partial void LogUnreadable(ILogger logger, string strategy, string failure);
}
