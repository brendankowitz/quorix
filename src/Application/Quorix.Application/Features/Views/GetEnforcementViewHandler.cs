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
/// <item>Whatever was stored this week (a row that arrived late, an action or an appeal decision recorded now, also one
/// begun earlier) waits until the week has closed, so watching the page does not date it.</item>
/// <item>An action's details show only when at least <see cref="MinOwners"/> different owners had an action of that
/// step that week. A ban always shows its step and reason, because the spec makes a ban's reason code public; who
/// decided it is withheld like the rest.</item>
/// <item>An action first recorded after its own week ended (Monday, 00:00 UTC) keeps its details withheld for good, except the public ones
/// of a ban, and counts toward no minimum and no tally: a reader who saw the week before knows which row is new. So does an
/// action recorded in time whose row was added after the week had first shown others, as a later rebuild can do.</item>
/// <item>No row says how its appeal went. What an appeal restores is public again at once, so the one row that changed
/// would be known to be its author's. The appeals of a week and step are counted together instead.</item>
/// <item>A row that is not shown leaves no trace: the page's length, its cursor and its validator depend only on the
/// items shown. So the cursor names the last of those, not a storage position, which a hidden row would shift. Only a page
/// that shows nothing goes on from a row it read or, when it read none, from a storage position.</item>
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

    /// <summary>
    /// The most histories one page reads only to count: first owners, and past it details are withheld; then, with what is
    /// left, appeals, and past it their counts are null.
    /// </summary>
    public const int MaxCountingReads = 50;

    /// <summary>
    /// How long after its end a week closes. A sanction that is being recorded as the week ends is stored by then, and
    /// the clocks of storage and this process may differ, so no row appears by itself just after the week shows.
    /// </summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromMinutes(10);

    public async Task<QxResult<EnforcementView>> HandleAsync(GetEnforcementView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset thisWeek = EnforcementListOrder.WeekOf(timeProvider.GetUtcNow() - SettleTime);

        // Rows that waited for a week to end appear, in any week, when it does. A cursor ends then too, so that nobody
        // reads on past them without noticing.
        string filter = Day(thisWeek);
        EnforcementCursor start = default;
        if (request.Cursor is not null && !EnforcementCursor.TryOpen(cursors, request.Cursor, filter, out start))
        {
            return ExpiredCursor();
        }

        if (await WalkAsync(start, thisWeek, cancellationToken) is not var (items, appeals, position))
        {
            return ExpiredCursor();
        }

        if (position is not { } next)
        {
            return QxResult.Success(new EnforcementView(items, appeals, null));
        }

        return QxResult.Success(new EnforcementView(items, appeals, next.Seal(cursors, filter))
        {
            ValidatorForm = new EnforcementView(items, appeals, next.Validator(cursors, filter)),
        });
    }

    // The items after a position, and the position to go on from: null when nothing more is shown. It is the last item
    // shown, also when a limit ends the page early. A page without items has to name a row that is not shown or, when no
    // row it read had a place, the storage page to read next, with the range that page belongs to. Null when storage no
    // longer accepts the page the cursor names.
    private async Task<(IReadOnlyList<EnforcementListItem> Items, IReadOnlyList<EnforcementAppeals> Appeals, EnforcementCursor? Position)?> WalkAsync(EnforcementCursor start, DateTimeOffset thisWeek, CancellationToken cancellationToken)
    {
        PageRead read = new(list, enforcement, logger, thisWeek, cancellationToken);
        if (await WalkAsync(read, start, thisWeek, cancellationToken) is not var (items, position))
        {
            return null;
        }

        // Last, so that counting appeals never takes a read that a row's own details need.
        return (items, await read.AppealsAsync(), position);
    }

    private async Task<(IReadOnlyList<EnforcementListItem> Items, EnforcementCursor? Position)?> WalkAsync(PageRead read, EnforcementCursor start, DateTimeOffset thisWeek, CancellationToken cancellationToken)
    {
        DateTimeOffset before = start.After is { } passed ? passed.ListingId.Timestamp.AddMilliseconds(1) : thisWeek;
        List<EnforcementListItem> items = [];
        EnforcementListPlace? lastShown = null;
        EnforcementListPlace? lastRead = null;
        string? token = start.PageToken;
        int scanned = 0;
        for (int pages = 0; pages < MaxPages; pages++)
        {
            Page<StoredEnforcementListEntry> page;
            try
            {
                page = await list.ListAsync(DateTimeOffset.UnixEpoch, before, ListingPageSize, token, cancellationToken);
            }
            catch (ArgumentException) when (pages == 0 && token is not null)
            {
                return null;
            }

            foreach (StoredEnforcementListEntry row in page.Items)
            {
                if (row.Place is not { } place)
                {
                    read.ReportUnreadable(row);
                    continue;
                }

                if (start.After is { } shown && !place.ComesAfter(shown))
                {
                    continue;
                }

                if (row.Entry is null)
                {
                    read.ReportUnreadable(row);
                }
                else if (row.Entry.ListedAt < thisWeek)
                {
                    if (scanned == MaxScanned)
                    {
                        return (items, new EnforcementCursor(lastShown ?? lastRead, null));
                    }

                    scanned++;
                    if (await read.ItemAsync(row.Entry) is { } item)
                    {
                        // One item more than fits, so that a cursor means that there is something to show.
                        if (items.Count == PageLimit)
                        {
                            return (items, new EnforcementCursor(lastShown, null));
                        }

                        items.Add(item);
                        if (!item.Withheld)
                        {
                            read.CountAppealsOf(row.Entry);
                        }

                        lastShown = place;
                    }
                }

                lastRead = place;
            }

            if (page.ContinuationToken is null)
            {
                return (items, null);
            }

            token = page.ContinuationToken;
        }

        return (items, (lastShown ?? lastRead) is { } reached ? new EnforcementCursor(reached, null) : start with { PageToken = token });
    }

    private static QxResult<EnforcementView> ExpiredCursor() =>
        QxResult.Failure<EnforcementView>(QxError.CursorExpired("Start the list again; this cursor cannot be used. Every cursor ends when a new week starts."));

    private static string Day(DateTimeOffset week) => week.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool IsBan(SanctionStep step) => step is SanctionStep.AgentBan or SanctionStep.OwnerBan;

    /// <summary>What was read of one week.</summary>
    /// <param name="Rows">Its first rows, without the ones that wait for this week to end or that joined after <paramref name="FirstClosing"/>: those count for nothing, so none is looked up to count.</param>
    /// <param name="Complete">Whether all its rows were read: a damaged row may be of any step.</param>
    /// <param name="FirstClosing">The week whose end first showed any of its rows, whatever their step.</param>
    private sealed record WeekRows(IReadOnlyList<EnforcementListEntry> Rows, bool Complete, DateTimeOffset FirstClosing);

    /// <summary>One request's reads: a week, a subject's history and a count are each read once however many rows need them.</summary>
    private sealed class PageRead(
        IEnforcementListStore list,
        IEnforcementStore enforcement,
        ILogger logger,
        DateTimeOffset thisWeek,
        CancellationToken cancellationToken)
    {
        private readonly Dictionary<NodeRef, IReadOnlyList<RecordedEnforcementAction>?> _histories = [];
        private readonly Dictionary<DateTimeOffset, WeekRows> _weeks = [];
        private readonly Dictionary<(DateTimeOffset Week, SanctionStep Step), bool> _enoughOwners = [];
        private readonly List<(DateTimeOffset Week, SanctionStep Step)> _shown = [];
        private readonly HashSet<string> _reported = [];
        private readonly HashSet<QxId> _mismatched = [];
        private int _countingReads;

        /// <summary>Logs a damaged row, once however many reads of this request return it.</summary>
        public void ReportUnreadable(StoredEnforcementListEntry row)
        {
            if (_reported.Add(row.Row))
            {
                LogRowUnreadable(logger, row.Row);
            }
        }

        /// <summary>What the ledger shows of <paramref name="entry"/>, or null when its action was never recorded or cannot be read.</summary>
        public async Task<EnforcementListItem?> ItemAsync(EnforcementListEntry entry)
        {
            if (await OriginalAsync(entry) is not { Action: { } original } recorded)
            {
                return null;
            }

            DateTimeOffset week = EnforcementListOrder.WeekOf(entry.ListingId.Timestamp);
            string weekOf = Day(week);
            bool withheld = await IsLateAsync(entry, recorded) || !await EnoughOwnersAsync(week, original.Step);
            if (withheld && !IsBan(original.Step))
            {
                return new EnforcementListItem(weekOf, Withheld: true, null, null, null, null);
            }

            return new EnforcementListItem(
                weekOf,
                withheld,
                NameOf(original.Step),
                PublicReasonCodes.For(original.ReasonCode),
                DurationOf(original),
                withheld ? null : Enum.IsDefined(original.DecidedBy) ? ViewNames.Snake(original.DecidedBy) : "other");
        }

        /// <summary>Asks <see cref="AppealsAsync"/> for the week and step of <paramref name="entry"/>, whose details show.</summary>
        public void CountAppealsOf(EnforcementListEntry entry) => _shown.Add((EnforcementListOrder.WeekOf(entry.ListingId.Timestamp), entry.Step));

        /// <summary>The appeals of each week and step asked for, in the order the page first shows them.</summary>
        public async Task<IReadOnlyList<EnforcementAppeals>> AppealsAsync()
        {
            List<EnforcementAppeals> appeals = [];
            foreach ((DateTimeOffset week, SanctionStep step) in _shown.DistinctBy(s => (s.Week, NameOf(s.Step))))
            {
                // Steps this build does not know share one name, so a count of one of them would be read as one of all.
                appeals.Add(new EnforcementAppeals(Day(week), NameOf(step), Enum.IsDefined(step) ? await CountAppealsAsync(week, step) : null));
            }

            return appeals;
        }

        // Null rather than a part: a count that leaves actions out would be read as one of all of them.
        private async Task<EnforcementAppealCounts?> CountAppealsAsync(DateTimeOffset week, SanctionStep step)
        {
            WeekRows read = await WeekAsync(week);
            if (!read.Complete)
            {
                return null;
            }

            EnforcementAppealCounts counts = new(0, 0, 0, 0, 0);
            foreach (EnforcementListEntry entry in read.Rows.Where(r => r.Step == step))
            {
                if (!MayCount(entry.Subject) || await HistoryAsync(entry.Subject) is not { } history)
                {
                    return null;
                }

                // A readable history without the action means that it was never recorded, so the ledger does not list it.
                if (await OriginalAsync(entry) is { Action: { } original } recorded && !await IsLateAsync(entry, recorded))
                {
                    if (WithAppealOf(counts, original, Settled(history, original)) is not { } more)
                    {
                        return null;
                    }

                    counts = more;
                }
            }

            return counts;
        }

        // The week whose end first showed the row: its own, or the later one in which it was listed.
        private static DateTimeOffset ClosingWeekOf(DateTimeOffset own, DateTimeOffset? listedAt) =>
            listedAt is { } at && EnforcementListOrder.WeekOf(at) is var listed && listed > own ? listed : own;

        // False once the reads made only to count are used up.
        private bool MayCount(NodeRef subject) => _histories.ContainsKey(subject) || _countingReads++ < MaxCountingReads;

        // Null also when the row and the action disagree: a damaged row must not show an action in another week, nor let
        // its owner count for a step the owner had no action of.
        private async Task<RecordedEnforcementAction?> OriginalAsync(EnforcementListEntry entry)
        {
            if ((await HistoryAsync(entry.Subject))?.FirstOrDefault(r => r.Action.Id == entry.ActionId && r.Action.Supersedes is null) is not { Action: { } original } recorded)
            {
                return null;
            }

            if (original.Step == entry.Step && EnforcementListOrder.WeekOf(original.StartsAt) == EnforcementListOrder.WeekOf(entry.ListingId.Timestamp))
            {
                return recorded;
            }

            if (_mismatched.Add(entry.ActionId))
            {
                LogRowMismatched(logger, new NodeRef(NodeType.EnforcementAction, entry.ActionId).ToString());
            }

            return null;
        }

        // First recorded after its own week ended, so the week first showed without it, also when it was recorded in the
        // ten minutes before that: HistoryAsync draws the same line, without SettleTime. Or listed after the week had shown
        // other rows. Either way a reader knows that the row is new, and may know from its text whose it is. A week without
        // rows that a rebuild fills before one Monday first shows then, so none of its rows is late for that.
        private async Task<bool> IsLateAsync(EnforcementListEntry entry, RecordedEnforcementAction original)
        {
            DateTimeOffset week = EnforcementListOrder.WeekOf(entry.ListingId.Timestamp);
            return EnforcementListOrder.WeekOf(original.RecordedAt) > week
                || ClosingWeekOf(week, entry.ListedAt) > (await WeekAsync(week)).FirstClosing;
        }

        // Without what was recorded this week: the time in an action's ID can be older, when a failed call was completed
        // now. Null when the history cannot be read as one: every action of that subject is then left out.
        private async Task<IReadOnlyList<RecordedEnforcementAction>?> HistoryAsync(NodeRef subject)
        {
            if (_histories.TryGetValue(subject, out IReadOnlyList<RecordedEnforcementAction>? known))
            {
                return known;
            }

            IReadOnlyList<RecordedEnforcementAction>? history = null;
            try
            {
                history = await EnforcementHistory.ReadRecordedBeforeAsync(enforcement, subject, thisWeek, cancellationToken);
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
            foreach (EnforcementListEntry entry in (await WeekAsync(week)).Rows)
            {
                if (entry.Step != step || entry.OwnerId is not { } owner || owners.Contains(owner))
                {
                    continue;
                }

                if (!MayCount(entry.Subject))
                {
                    return false;
                }

                // A sanction that failed half way leaves a row without an action. It must not vouch for others, nor may a late one.
                if (await OriginalAsync(entry) is { } recorded && !await IsLateAsync(entry, recorded) && owners.Add(owner) && owners.Count == MinOwners)
                {
                    return true;
                }
            }

            return false;
        }

        private async Task<WeekRows> WeekAsync(DateTimeOffset week)
        {
            if (_weeks.TryGetValue(week, out WeekRows? known))
            {
                return known;
            }

            List<EnforcementListEntry> rows = [];
            bool full = false;
            bool damaged = false;
            DateTimeOffset? first = null;
            string? token = null;
            for (int reads = 0; reads < MaxWeekReads; reads++)
            {
                Page<StoredEnforcementListEntry> page = await list.ListAsync(week, week.AddDays(7), MaxWeekRows, token, cancellationToken);
                foreach (StoredEnforcementListEntry row in page.Items)
                {
                    if (row.ListedAt < thisWeek && ClosingWeekOf(week, row.ListedAt) is var closing && !(closing >= first))
                    {
                        first = closing;
                    }

                    if (row.Entry is null)
                    {
                        ReportUnreadable(row);

                        // One that arrived this week waits like any other row. When its time is unknown too, the count is not whole.
                        damaged |= row.ListedAt is not { } listedAt || listedAt < thisWeek;
                    }
                    else if (row.Entry.ListedAt < thisWeek)
                    {
                        if (rows.Count == MaxWeekRows)
                        {
                            full = true;
                            break;
                        }

                        rows.Add(row.Entry);
                    }
                }

                token = page.ContinuationToken;
                if (token is null || full)
                {
                    break;
                }
            }

            // A row that was not read may have shown first, so then only a row listed in the week itself is sure not to be new.
            bool all = token is null && !full;
            DateTimeOffset firstClosing = all ? first ?? week : week;
            WeekRows read = new([.. rows.Where(r => ClosingWeekOf(week, r.ListedAt) <= firstClosing)], all && !damaged, firstClosing);
            _weeks.Add(week, read);
            return read;
        }

        // The latest link of the chain, in a history that holds nothing of this week. The count ends a damaged chain that loops.
        private static EnforcementAction Settled(IReadOnlyList<RecordedEnforcementAction> history, EnforcementAction original)
        {
            EnforcementAction current = original;
            for (int i = 0; i < history.Count; i++)
            {
                if (history.FirstOrDefault(r => r.Action.Supersedes == current.Id) is not { Action: { } next })
                {
                    break;
                }

                current = next;
            }

            return current;
        }

        private static string NameOf(SanctionStep step) => Enum.IsDefined(step) ? ViewNames.Snake(step) : "other";

        // Never how long: when an action ends, its text or its agent's tier changes back on a date everyone can see, so the
        // days would tell whose it was.
        private static string DurationOf(EnforcementAction original) => original switch
        {
            { Step: SanctionStep.ContentQuarantine } or { EndsAt: not null } => "temporary",
            { Step: SanctionStep.Notice } => "none",
            _ when IsBan(original.Step) || original.Step == SanctionStep.ContentRemoval => "permanent",
            _ => "open_ended",
        };

        // Null for a state this version does not know.
        private static EnforcementAppealCounts? WithAppealOf(EnforcementAppealCounts counts, EnforcementAction original, EnforcementAction current) =>
            ContentQuarantineLinks.WasWithdrawn(original, current)
                ? counts with { Withdrawn = counts.Withdrawn + 1 }
                : current.Appeal switch
                {
                    AppealState.None => counts with { None = counts.None + 1 },
                    AppealState.Requested => counts with { Requested = counts.Requested + 1 },
                    AppealState.Upheld => counts with { Upheld = counts.Upheld + 1 },
                    AppealState.Overturned => counts with { Overturned = counts.Overturned + 1 },
                    _ => null,
                };
    }

    [LoggerMessage(EventId = 3124, Level = LogLevel.Error, Message = "Enforcement ledger: the row with key {Row} cannot be read; it is left out.")]
    private static partial void LogRowUnreadable(ILogger logger, string row);

    [LoggerMessage(EventId = 3126, Level = LogLevel.Error, Message = "Enforcement ledger: the row of action {Action} names another step or week than the action has; it is left out.")]
    private static partial void LogRowMismatched(ILogger logger, string action);

    [LoggerMessage(EventId = 3125, Level = LogLevel.Error, Message = "Enforcement ledger: the enforcement history of {Subject} cannot be read ({Failure}); its actions are left out.")]
    private static partial void LogHistoryUnreadable(ILogger logger, string subject, string failure);
}
