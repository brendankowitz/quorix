// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Appeals;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Walks <c>EnforcementList</c>, latest week first, and shows each action without letting a reader tell whose it was.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Only closed weeks show, dated by the week, in an order that says nothing about time (<see cref="EnforcementListOrder"/>).</item>
/// <item>Whatever happened this week (a row that arrived late, an appeal decision) waits until the week has closed, so
/// watching the page does not date it.</item>
/// <item>An action's details show only when at least <see cref="MinOwners"/> different owners had an action of that
/// step that week. A ban always shows its step and reason, because the spec makes a ban's reason code public; who
/// decided it and its appeal are withheld like the rest.</item>
/// <item>A row that is not shown leaves no trace: the page's length, its cursor and its validator depend only on the
/// items shown. So the cursor names the last of those, never a storage position, which a hidden row would shift.</item>
/// </list>
/// The listing row only points at an action. What is shown comes from the recorded history, so a row whose action was
/// never recorded shows nothing, and counts for nobody.
/// </remarks>
public sealed partial class GetEnforcementViewHandler(
    IEnforcementListStore list,
    IEnforcementStore enforcement,
    CursorProtector cursors,
    TimeProvider timeProvider,
    ILogger<GetEnforcementViewHandler> logger) : IRequestHandler<GetEnforcementView, QxResult<EnforcementView>>
{
    /// <summary>The most items one page returns.</summary>
    public const int PageLimit = 20;

    /// <summary>The most rows whose action one page looks up. A row that waits for this week to end needs no lookup.</summary>
    public const int MaxScanned = 50;

    /// <summary>The most listing reads one page makes, not counting the reads of a week for <see cref="MinOwners"/>.</summary>
    public const int MaxPages = 4;

    /// <summary>Rows asked of the listing per read.</summary>
    public const int ListingPageSize = 100;

    /// <summary>How many different owners must have had an action of one step in one week before its details show.</summary>
    public const int MinOwners = 3;

    /// <summary>
    /// The most rows of one week looked at to count owners. Rows past it can only make the ledger show less. A row that
    /// waits for this week to end is not one of them: it would push out another, and so show that it arrived.
    /// </summary>
    public const int MaxWeekRows = 100;

    /// <summary>The most listing reads made to find those rows of one week.</summary>
    public const int MaxWeekReads = 4;

    /// <summary>The most histories one page reads only to count owners. Past it, details are withheld.</summary>
    public const int MaxCountingReads = 50;

    /// <summary>
    /// How long after its end a week closes. A sanction that is being recorded as the week ends is stored by then, and
    /// the clocks of storage and this process may differ, so no row appears by itself just after the week shows.
    /// </summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromMinutes(10);

    private const string Audience = "enforcement-view";

    public async Task<QxResult<EnforcementView>> HandleAsync(GetEnforcementView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset thisWeek = EnforcementListOrder.WeekOf(timeProvider.GetUtcNow() - SettleTime);

        // Rows that waited for a week to end appear, in any week, when it does. A cursor ends then too, so that nobody
        // reads on past them without noticing.
        string filter = Day(thisWeek);
        QxId? after = null;
        if (request.Cursor is not null)
        {
            if (!ListCursor.TryOpen(cursors, request.Cursor, Audience, filter, out ListCursor opened) || opened is not { PageToken: null, LastExamined: { } last })
            {
                return ExpiredCursor();
            }

            after = last;
        }

        (IReadOnlyList<EnforcementListItem> items, QxId? position) = await WalkAsync(after, thisWeek, cancellationToken);
        if (position is not { } reached)
        {
            return QxResult.Success(new EnforcementView(items, null));
        }

        ListCursor next = new(null, reached);
        return QxResult.Success(new EnforcementView(items, next.Seal(cursors, Audience, filter))
        {
            ValidatorForm = new EnforcementView(items, next.Validator(cursors, Audience, filter)),
        });
    }

    // The items after a position, and the position to go on from: null when nothing more is shown. It is the last item
    // shown, also when a limit ends the page early; only a page without items has to name a row that is not shown.
    private async Task<(IReadOnlyList<EnforcementListItem> Items, QxId? Position)> WalkAsync(QxId? after, DateTimeOffset thisWeek, CancellationToken cancellationToken)
    {
        PageRead read = new(list, enforcement, logger, thisWeek, cancellationToken);
        DateTimeOffset before = after is { } passed ? passed.Timestamp.AddMilliseconds(1) : thisWeek;
        List<EnforcementListItem> items = [];
        QxId? lastShown = null;
        QxId? lastRead = null;
        string? token = null;
        int scanned = 0;
        for (int pages = 0; pages < MaxPages; pages++)
        {
            Page<StoredEnforcementListEntry> page = await list.ListAsync(DateTimeOffset.UnixEpoch, before, ListingPageSize, token, cancellationToken);
            foreach (StoredEnforcementListEntry row in page.Items)
            {
                if (row.ListingId is not { } listingId)
                {
                    LogRowUnreadable(logger, row.Row);
                    continue;
                }

                if (after is { } shown && listingId >= shown)
                {
                    continue;
                }

                if (row.Entry is null)
                {
                    LogRowUnreadable(logger, row.Row);
                }
                else if (row.Entry.ListedAt < thisWeek)
                {
                    if (scanned == MaxScanned)
                    {
                        return (items, lastShown ?? lastRead);
                    }

                    scanned++;
                    if (await read.ItemAsync(row.Entry) is { } item)
                    {
                        // One item more than fits, so that a cursor means that there is something to show.
                        if (items.Count == PageLimit)
                        {
                            return (items, lastShown);
                        }

                        items.Add(item);
                        lastShown = listingId;
                    }
                }

                lastRead = listingId;
            }

            if (page.ContinuationToken is null)
            {
                return (items, null);
            }

            token = page.ContinuationToken;
        }

        return (items, lastShown ?? lastRead ?? throw new InvalidOperationException("The enforcement listing returned only empty pages."));
    }

    private static QxResult<EnforcementView> ExpiredCursor() =>
        QxResult.Failure<EnforcementView>(QxError.CursorExpired("Start the list again; this cursor cannot be used. Every cursor ends when a new week starts."));

    private static string Day(DateTimeOffset week) => week.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool IsBan(SanctionStep step) => step is SanctionStep.AgentBan or SanctionStep.OwnerBan;

    /// <summary>One request's reads: a week, a subject's history and a count are each read once however many rows need them.</summary>
    private sealed class PageRead(
        IEnforcementListStore list,
        IEnforcementStore enforcement,
        ILogger logger,
        DateTimeOffset thisWeek,
        CancellationToken cancellationToken)
    {
        private readonly Dictionary<NodeRef, IReadOnlyList<EnforcementAction>?> _histories = [];
        private readonly Dictionary<DateTimeOffset, IReadOnlyList<EnforcementListEntry>> _weeks = [];
        private readonly Dictionary<(DateTimeOffset Week, SanctionStep Step), bool> _enoughOwners = [];
        private int _countingReads;

        /// <summary>What the ledger shows of <paramref name="entry"/>, or null when its action was never recorded or cannot be read.</summary>
        public async Task<EnforcementListItem?> ItemAsync(EnforcementListEntry entry)
        {
            if (await OriginalAsync(entry) is not { } original)
            {
                return null;
            }

            DateTimeOffset week = EnforcementListOrder.WeekOf(entry.ListingId.Timestamp);
            string weekOf = Day(week);
            bool withheld = !await EnoughOwnersAsync(week, original.Step);
            if (withheld && !IsBan(original.Step))
            {
                return new EnforcementListItem(weekOf, Withheld: true, null, null, null, null, null);
            }

            return new EnforcementListItem(
                weekOf,
                withheld,
                Enum.IsDefined(original.Step) ? ViewNames.Snake(original.Step) : "other",
                PublicReasonCodes.For(original.ReasonCode),
                DurationOf(original),
                withheld ? null : original.DecidedBy == DecisionMaker.Human ? "human" : "automated",
                withheld ? null : AppealOf(original, Settled(_histories[entry.Subject]!, original)));
        }

        private async Task<EnforcementAction?> OriginalAsync(EnforcementListEntry entry) =>
            (await HistoryAsync(entry.Subject))?.FirstOrDefault(a => a.Id == entry.ActionId && a.Supersedes is null);

        // Null when the history cannot be read as one: every action of that subject is then left out.
        private async Task<IReadOnlyList<EnforcementAction>?> HistoryAsync(NodeRef subject)
        {
            if (_histories.TryGetValue(subject, out IReadOnlyList<EnforcementAction>? known))
            {
                return known;
            }

            IReadOnlyList<EnforcementAction>? history = null;
            try
            {
                history = await EnforcementHistory.ReadAllAsync(enforcement, subject, cancellationToken);
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                LogHistoryUnreadable(logger, subject.ToString(), exception.GetType().Name);
            }

            _histories.Add(subject, history);
            return history;
        }

        private async Task<bool> EnoughOwnersAsync(DateTimeOffset week, SanctionStep step)
        {
            if (!_enoughOwners.TryGetValue((week, step), out bool enough))
            {
                enough = await CountOwnersAsync(week, step);
                _enoughOwners.Add((week, step), enough);
            }

            return enough;
        }

        // Every shortcut here undercounts: an unread row, an unknown owner and a spent budget can only withhold more.
        private async Task<bool> CountOwnersAsync(DateTimeOffset week, SanctionStep step)
        {
            HashSet<QxId> owners = [];
            foreach (EnforcementListEntry entry in await WeekAsync(week))
            {
                if (entry.Step != step || entry.OwnerId is not { } owner || owners.Contains(owner))
                {
                    continue;
                }

                if (!_histories.ContainsKey(entry.Subject) && _countingReads++ >= MaxCountingReads)
                {
                    return false;
                }

                // A sanction that failed half way leaves a row without an action. It must not vouch for others.
                if (await OriginalAsync(entry) is not null && owners.Add(owner) && owners.Count == MinOwners)
                {
                    return true;
                }
            }

            return false;
        }

        // The week's first rows, without the ones that wait for this week to end.
        private async Task<IReadOnlyList<EnforcementListEntry>> WeekAsync(DateTimeOffset week)
        {
            if (_weeks.TryGetValue(week, out IReadOnlyList<EnforcementListEntry>? known))
            {
                return known;
            }

            List<EnforcementListEntry> rows = [];
            string? token = null;
            for (int reads = 0; reads < MaxWeekReads; reads++)
            {
                Page<StoredEnforcementListEntry> page = await list.ListAsync(week, week.AddDays(7), MaxWeekRows, token, cancellationToken);
                rows.AddRange(page.Items.Select(r => r.Entry).OfType<EnforcementListEntry>().Where(e => e.ListedAt < thisWeek).Take(MaxWeekRows - rows.Count));
                token = page.ContinuationToken;
                if (token is null || rows.Count == MaxWeekRows)
                {
                    break;
                }
            }

            _weeks.Add(week, rows);
            return rows;
        }

        // The latest link of the chain that was recorded before this week. A link's ID carries its own time; its
        // StartsAt is copied from the original. Following only older links also ends a damaged chain that loops.
        private EnforcementAction Settled(IReadOnlyList<EnforcementAction> history, EnforcementAction original)
        {
            EnforcementAction current = original;
            for (int i = 0; i < history.Count; i++)
            {
                if (history.FirstOrDefault(a => a.Supersedes == current.Id) is not { } next || next.Id.Timestamp >= thisWeek)
                {
                    break;
                }

                current = next;
            }

            return current;
        }

        private static EnforcementDuration DurationOf(EnforcementAction original) => original switch
        {
            { EndsAt: { } end } => new("days", Math.Max(1, (int)Math.Ceiling((end - original.StartsAt).TotalDays))),
            { Step: SanctionStep.Notice } => new("none", null),
            _ when IsBan(original.Step) || original.Step == SanctionStep.ContentRemoval => new("permanent", null),
            _ => new("open_ended", null),
        };

        private static string AppealOf(EnforcementAction original, EnforcementAction current) =>
            ContentQuarantineLinks.WasWithdrawn(original, current) ? "withdrawn" : ViewNames.Snake(current.Appeal);
    }

    [LoggerMessage(EventId = 3124, Level = LogLevel.Error, Message = "Enforcement ledger: the row with key {Row} cannot be read; it is left out.")]
    private static partial void LogRowUnreadable(ILogger logger, string row);

    [LoggerMessage(EventId = 3125, Level = LogLevel.Error, Message = "Enforcement ledger: the enforcement history of {Subject} cannot be read ({Failure}); its actions are left out.")]
    private static partial void LogHistoryUnreadable(ILogger logger, string subject, string failure);
}
