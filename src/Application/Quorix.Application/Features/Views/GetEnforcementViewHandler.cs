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
using Quorix.Application.Verifiers;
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
/// step that week, bans included: a banned agent's page disappears and returns when the ban is overturned, so whoever
/// watched it could match a lone ban to the agent.</item>
/// <item>An action first recorded, or added to the listing, after its own week ended (Monday, 00:00 UTC) keeps its details withheld for good
/// and counts toward no minimum and no tally: a reader who saw the week before knows which row is new.</item>
/// <item>No row says how its appeal went. What an appeal restores is public again at once, so the one row that changed
/// would be known to be its author's. The appeals of a week and step are counted together instead.</item>
/// <item>A change of the trusted verifier role is no sanction, and the agent's profile lists it with its date. So its row always
/// shows its details, under a step of its own (<see cref="RoleChangeStep"/>), and counts toward no minimum and no tally.</item>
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
    /// <summary>The step shown for a change of the trusted verifier role; it is recorded as a notice.</summary>
    public const string RoleChangeStep = "verifier_role";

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
    /// The most rows of one week looked at to count owners. Rows past it can only make the ledger show less. A row listed
    /// after the week is not one of them: it would push out another, and so show that it arrived.
    /// </summary>
    public const int MaxWeekRows = 100;

    /// <summary>The most listing reads made to find those rows of one week.</summary>
    public const int MaxWeekReads = 4;

    /// <summary>
    /// The most actions one page reads only to count, on top of <see cref="MaxScanned"/>: first owners, and past it details
    /// are withheld; then, with what is left, to leave out of the appeals what counts for nothing without reading its history.
    /// </summary>
    public const int MaxCountingReads = 50;

    /// <summary>
    /// The most storage pages of histories one page reads, all of them to count appeals. Past it the counts are null, never a
    /// part. A history of more than <see cref="EnforcementHistory.MaxActions"/> actions is not counted either.
    /// </summary>
    public const int MaxHistoryPages = 50;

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
                        if (item is { Withheld: false, Step: not RoleChangeStep })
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

    /// <summary>One request's reads: a week, an action, a subject's history and a count are each read once however many rows need them.</summary>
    private sealed class PageRead(
        IEnforcementListStore list,
        IEnforcementStore enforcement,
        ILogger logger,
        DateTimeOffset thisWeek,
        CancellationToken cancellationToken)
    {
        private readonly Dictionary<(NodeRef Subject, QxId ActionId), RecordedEnforcementAction?> _originals = [];
        private readonly Dictionary<NodeRef, IReadOnlyList<RecordedEnforcementAction>?> _histories = [];
        private readonly Dictionary<DateTimeOffset, (IReadOnlyList<EnforcementListEntry> Rows, bool Complete)> _weeks = [];
        private readonly Dictionary<(DateTimeOffset Week, SanctionStep Step), bool> _enoughOwners = [];
        private readonly List<(DateTimeOffset Week, SanctionStep Step)> _shown = [];
        private readonly HashSet<string> _reported = [];
        private readonly HashSet<QxId> _mismatched = [];
        private readonly HashSet<QxId> _unreadable = [];
        private int _countingReads;
        private int _historyPages;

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
            if (VerifierReasonCodes.IsRoleChange(original))
            {
                return new EnforcementListItem(weekOf, Withheld: false, RoleChangeStep, original.ReasonCode, "none", original.DecidedBy == DecisionMaker.Operator ? "operator" : "automated");
            }

            if (IsLate(entry, recorded) || !await EnoughOwnersAsync(week, original.Step))
            {
                return new EnforcementListItem(weekOf, Withheld: true, null, null, null, null);
            }

            return new EnforcementListItem(
                weekOf,
                Withheld: false,
                NameOf(original.Step),
                PublicReasonCodes.For(original.ReasonCode),
                DurationOf(original),
                Enum.IsDefined(original.DecidedBy) ? ViewNames.Snake(original.DecidedBy) : "other");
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
            (IReadOnlyList<EnforcementListEntry> rows, bool complete) = await WeekAsync(week);
            if (!complete)
            {
                return null;
            }

            EnforcementAppealCounts counts = new(0, 0, 0, 0, 0);
            foreach (EnforcementListEntry entry in rows.Where(r => r.Step == step))
            {
                // Looked up first, so that a row which counts for nothing takes no page of a history from those that do.
                if (MayCount(entry))
                {
                    RecordedEnforcementAction? known = await OriginalAsync(entry);
                    if (_unreadable.Contains(entry.ActionId))
                    {
                        return null;
                    }

                    if (known is null || IsLate(entry, known) || VerifierReasonCodes.IsRoleChange(known.Action))
                    {
                        continue;
                    }
                }

                if (await HistoryAsync(entry.Subject) is not { } history)
                {
                    return null;
                }

                // A readable history without the action means that it was never recorded, so the ledger does not list it.
                if (history.FirstOrDefault(r => r.Action.Id == entry.ActionId) is { Action: { } original } recorded && OriginalOf(entry, recorded) is not null && !IsLate(entry, recorded) && !VerifierReasonCodes.IsRoleChange(original))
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

        // Not when the time is unknown.
        private static bool IsListedInItsWeek(EnforcementListEntry entry) =>
            entry.ListedAt is { } listedAt && EnforcementListOrder.WeekOf(listedAt) <= EnforcementListOrder.WeekOf(entry.ListingId.Timestamp);

        // False once the reads made only to count are used up.
        private bool MayCount(EnforcementListEntry entry) => _originals.ContainsKey((entry.Subject, entry.ActionId)) || _countingReads++ < MaxCountingReads;

        // Read by its key, so how long the history of its subject is, or has become, changes nothing. Null when it was never
        // recorded, waits for this week to end or cannot be read.
        private async Task<RecordedEnforcementAction?> OriginalAsync(EnforcementListEntry entry)
        {
            if (!_originals.TryGetValue((entry.Subject, entry.ActionId), out RecordedEnforcementAction? recorded))
            {
                try
                {
                    recorded = await enforcement.GetRecordedAsync(entry.Subject, entry.ActionId, cancellationToken);
                }
                catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                {
                    _unreadable.Add(entry.ActionId);
                    LogActionUnreadable(logger, new NodeRef(NodeType.EnforcementAction, entry.ActionId).ToString(), exception.GetType().Name);
                }

                _originals.Add((entry.Subject, entry.ActionId), recorded);
            }

            return recorded is not null && IsSettled(recorded) ? OriginalOf(entry, recorded) : null;
        }

        // Not what was recorded this week: the time in an action's ID can be older, when a failed call was completed now.
        private bool IsSettled(RecordedEnforcementAction recorded) => recorded.RecordedAt < thisWeek;

        // Null also when the row and the action disagree: a damaged row must not show an action in another week, nor let
        // its owner count for a step the owner had no action of, or for an action against somebody else.
        private RecordedEnforcementAction? OriginalOf(EnforcementListEntry entry, RecordedEnforcementAction recorded)
        {
            EnforcementAction original = recorded.Action;
            if (original.Id != entry.ActionId || original.Supersedes is not null)
            {
                return null;
            }

            if (original.Subject == entry.Subject && original.Step == entry.Step && EnforcementListOrder.WeekOf(original.StartsAt) == EnforcementListOrder.WeekOf(entry.ListingId.Timestamp))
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
        // ten minutes before that: IsSettled draws the same line, without SettleTime. Or listed after it, as by a
        // rebuild: a reader may know from its text whose the new row is. Decided by the row alone, never by the others of its
        // week: an edit outside the application moves the stored time of a row later, and that must not open another.
        private static bool IsLate(EnforcementListEntry entry, RecordedEnforcementAction original) =>
            !IsListedInItsWeek(entry) || EnforcementListOrder.WeekOf(original.RecordedAt) > EnforcementListOrder.WeekOf(original.Action.StartsAt);

        // The settled part of a history, for its appeals only. Null when it cannot be read as one, or not within the pages left.
        private async Task<IReadOnlyList<RecordedEnforcementAction>?> HistoryAsync(NodeRef subject)
        {
            if (!_histories.TryGetValue(subject, out IReadOnlyList<RecordedEnforcementAction>? history))
            {
                try
                {
                    history = await ReadHistoryAsync(subject);
                }
                catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
                {
                    LogHistoryUnreadable(logger, subject.ToString(), exception.GetType().Name);
                }

                _histories.Add(subject, history);
            }

            return history;
        }

        private async Task<IReadOnlyList<RecordedEnforcementAction>?> ReadHistoryAsync(NodeRef subject)
        {
            List<RecordedEnforcementAction> history = [];
            Dictionary<QxId, RecordedEnforcementAction> stored = [];
            string? token = null;
            do
            {
                if (_historyPages == MaxHistoryPages)
                {
                    return null;
                }

                _historyPages++;
                Page<RecordedEnforcementAction> page = await enforcement.ListRecordedAsync(subject, EnforcementHistory.PageSize, token, cancellationToken);
                foreach (RecordedEnforcementAction recorded in page.Items)
                {
                    stored[recorded.Action.Id] = recorded;
                }

                history.AddRange(page.Items.Where(IsSettled));
                if (history.Count > EnforcementHistory.MaxActions)
                {
                    throw new EnforcementHistoryTooLongException($"The enforcement history of {subject} exceeds {EnforcementHistory.MaxActions} actions.");
                }

                token = page.ContinuationToken;
            }
            while (token is not null);

            // A damaged row under this subject that names another: its appeal state must not count for this one.
            if (history.Any(r => r.Action.Subject != subject))
            {
                throw new InvalidDataException($"The enforcement history of {subject} holds an action against another subject.");
            }

            // Otherwise a decision would be lost, or counted for another action. Known only now that the history is whole.
            HashSet<QxId> superseded = [];
            if (!history.All(r => LeadsToAnOriginal(r.Action, stored) && (r.Action.Supersedes is not { } earlier || superseded.Add(earlier))))
            {
                throw new InvalidDataException($"The enforcement history of {subject} holds a link that does not follow its action.");
            }

            return history;
        }

        // Every link keeps the step and the start of the action it supersedes. A link recorded this week is stored, though it
        // does not count yet, so what it follows is not looked at before the week closes.
        private bool LeadsToAnOriginal(EnforcementAction link, Dictionary<QxId, RecordedEnforcementAction> stored)
        {
            EnforcementAction current = link;
            for (int i = 0; i < stored.Count; i++)
            {
                if (current.Supersedes is not { } earlier)
                {
                    return true;
                }

                if (!stored.TryGetValue(earlier, out RecordedEnforcementAction? previous) || previous.Action.Step != link.Step || previous.Action.StartsAt != link.StartsAt)
                {
                    return false;
                }

                if (!IsSettled(previous))
                {
                    return true;
                }

                current = previous.Action;
            }

            return false;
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

                if (!MayCount(entry))
                {
                    return false;
                }

                // A sanction that failed half way leaves a row without an action. It must not vouch for others, nor may a late one or a role change.
                if (await OriginalAsync(entry) is { } recorded && !IsLate(entry, recorded) && !VerifierReasonCodes.IsRoleChange(recorded.Action) && owners.Add(owner) && owners.Count == MinOwners)
                {
                    return true;
                }
            }

            return false;
        }

        // The week's first rows, without the ones listed after it, which count for nothing, and whether they are all of them: a
        // damaged row may be of any step.
        private async Task<(IReadOnlyList<EnforcementListEntry> Rows, bool Complete)> WeekAsync(DateTimeOffset week)
        {
            if (_weeks.TryGetValue(week, out (IReadOnlyList<EnforcementListEntry> Rows, bool Complete) known))
            {
                return known;
            }

            List<EnforcementListEntry> rows = [];
            bool full = false;
            bool damaged = false;
            string? token = null;
            for (int reads = 0; reads < MaxWeekReads; reads++)
            {
                Page<StoredEnforcementListEntry> page = await list.ListAsync(week, week.AddDays(7), MaxWeekRows, token, cancellationToken);
                foreach (StoredEnforcementListEntry row in page.Items)
                {
                    if (row.Entry is null)
                    {
                        ReportUnreadable(row);

                        // Its time may be that of the damage, so it cannot be told from a row that counted before.
                        damaged = true;
                    }
                    else if (IsListedInItsWeek(row.Entry))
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

            (IReadOnlyList<EnforcementListEntry>, bool) read = (rows, token is null && !full && !damaged);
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
            { Step: SanctionStep.AgentBan or SanctionStep.OwnerBan or SanctionStep.ContentRemoval } => "permanent",
            _ => "open_ended",
        };

        // Null for a state this version does not know, also of a quarantine that ended early.
        private static EnforcementAppealCounts? WithAppealOf(EnforcementAppealCounts counts, EnforcementAction original, EnforcementAction current) =>
            Enum.IsDefined(current.Appeal) && ContentQuarantineLinks.WasWithdrawn(original, current)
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

    [LoggerMessage(EventId = 3126, Level = LogLevel.Error, Message = "Enforcement ledger: the row of action {Action} names another subject, step or week than the action has; it is left out.")]
    private static partial void LogRowMismatched(ILogger logger, string action);

    [LoggerMessage(EventId = 3127, Level = LogLevel.Error, Message = "Enforcement ledger: action {Action} cannot be read ({Failure}); it is left out.")]
    private static partial void LogActionUnreadable(ILogger logger, string action, string failure);

    [LoggerMessage(EventId = 3125, Level = LogLevel.Error, Message = "Enforcement ledger: the enforcement history of {Subject} cannot be read ({Failure}); appeals of its steps are not counted.")]
    private static partial void LogHistoryUnreadable(ILogger logger, string subject, string failure);
}
