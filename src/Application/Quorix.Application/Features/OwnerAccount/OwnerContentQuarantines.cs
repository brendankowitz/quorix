// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Application.Appeals;
using Quorix.Application.Enforcement;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Reads;
using Quorix.Application.Standing;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.OwnerAccount;

/// <summary>
/// One page of an owner's content quarantines, and of the removals a moderator made of its agents' content, merged
/// across its agents and newest first. The account page also
/// holds the owner's keys and passkeys, so a quarantine that fails on its own data (an enforcement history over its
/// bound, a malformed row) is logged and left out, and the page says it is incomplete. A storage fault and
/// cancellation still fail the read.
/// </summary>
public sealed partial class OwnerContentQuarantines(
    IContentQuarantineStore quarantines,
    IEnforcementStore enforcement,
    NodeReader nodes,
    ContentAuthors authors,
    ReadVisibility visibility,
    TimeProvider timeProvider,
    ILogger<OwnerContentQuarantines> logger)
{
    /// <summary>The most content quarantines one page shows.</summary>
    public const int PageSize = 20;

    /// <summary>The most storage pages one read fetches, empty pages included, across every agent scan.</summary>
    public const int MaxPages = 400;

    private const int PointerPageSize = 25;

    /// <summary>The most pointers one page examines, so a run of stale pointers cannot make the read unbounded.</summary>
    private const int MaxExamined = 400;

    /// <summary>
    /// The most subjects one page reads the enforcement history of. Each history is read once and spans at most
    /// <see cref="EnforcementHistory.MaxPages"/> storage pages, so this bounds the reads that <see cref="MaxPages"/> does not count.
    /// </summary>
    public const int MaxSubjects = 50;

    public async Task<OwnerContentQuarantinePage> ReadAsync(
        IReadOnlyList<Agent> mine,
        ContentQuarantineCursor? after,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset notBefore = now - SanctionPolicy.AppealWindow;
        PageBudget budget = new();
        AgentScan[] scans = [.. mine.Select(agent => new AgentScan(agent))];
        List<ContentQuarantineListing> shown = [];
        ContentQuarantineCursor? examined = null;

        // One read per subject, kept for this page only. A read that failed is kept too, so every pointer of that
        // subject fails the same way without reading again.
        Dictionary<NodeRef, Task<IReadOnlyList<EnforcementAction>>> histories = [];
        int checkedPointers = 0;
        bool itemsMissing = false;

        while (shown.Count < PageSize && checkedPointers < MaxExamined && histories.Count < MaxSubjects)
        {
            AgentScan? next = null;
            foreach (AgentScan scan in scans)
            {
                if (!await EnsureAsync(scan))
                {
                    return BudgetSpent();
                }

                if (scan.Current is not { } pointer)
                {
                    continue;
                }

                if (next?.Current is not { } held || Newer(pointer, held))
                {
                    next = scan;
                }
            }

            if (next?.Current is not { } chosen)
            {
                return new OwnerContentQuarantinePage(shown, null, itemsMissing);
            }

            checkedPointers++;
            examined = chosen.Cursor;
            next.Advance();
            try
            {
                if (await TryListAsync(next.Agent, chosen, histories, now, cancellationToken) is { } listing)
                {
                    shown.Add(listing);
                }
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                itemsMissing = true;
                LogQuarantineFailed(logger, new NodeRef(NodeType.EnforcementAction, chosen.ActionId).ToString(), chosen.Subject.ToString(), exception);
            }
        }

        // Stopped by the page size, the pointer limit or the subject limit: an older page is offered only when a pointer remains.
        foreach (AgentScan scan in scans)
        {
            if (!await EnsureAsync(scan))
            {
                return BudgetSpent();
            }

            if (scan.Current is not null)
            {
                return new OwnerContentQuarantinePage(shown, examined, itemsMissing);
            }
        }

        return new OwnerContentQuarantinePage(shown, null, itemsMissing);

        // Every pointer not examined yet is older than the last one examined, whichever agent's it is, because each was
        // chosen with the next pointer of every agent at hand. So the next page goes on from there and loses none. When
        // the whole budget went by without one, going on would only repeat that, so the list ends and says so.
        OwnerContentQuarantinePage BudgetSpent() => new(shown, examined, itemsMissing || examined is null);

        // False when the page budget is used up. A scan that fails on its own data ends there; the others go on.
        async Task<bool> EnsureAsync(AgentScan scan)
        {
            try
            {
                return await scan.EnsureAsync(quarantines, budget, notBefore, after, cancellationToken);
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                itemsMissing = true;
                scan.Stop();
                LogScanFailed(logger, new NodeRef(NodeType.Agent, scan.Agent.Id).ToString(), exception);
                return true;
            }
        }
    }

    [LoggerMessage(EventId = 3051, Level = LogLevel.Error, Message = "Owner account: content quarantine {Action} on {Subject} failed on its own data; left off the list, which says it is incomplete.")]
    private static partial void LogQuarantineFailed(ILogger logger, string action, string subject, Exception exception);

    [LoggerMessage(EventId = 3052, Level = LogLevel.Error, Message = "Owner account: the content quarantines of {Agent} could not all be read; the list says it is incomplete.")]
    private static partial void LogScanFailed(ILogger logger, string agent, Exception exception);

    private async Task<ContentQuarantineListing?> TryListAsync(Agent agent, ContentQuarantinePointer pointer, Dictionary<NodeRef, Task<IReadOnlyList<EnforcementAction>>> histories, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await nodes.GetAsync(pointer.Subject, cancellationToken) is not { } node || node.AuthorAgentId != agent.Id)
        {
            return null;
        }

        if (!histories.TryGetValue(pointer.Subject, out Task<IReadOnlyList<EnforcementAction>>? read))
        {
            histories[pointer.Subject] = read = EnforcementHistory.ReadAllAsync(enforcement, pointer.Subject, cancellationToken);
        }

        IReadOnlyList<EnforcementAction> history = await read;
        if (ContentQuarantineLinks.Original(history, pointer.ActionId) is not { } original
            || ContentQuarantineLinks.Current(history, pointer.ActionId) is not { } current
            || current.Step is not (SanctionStep.ContentQuarantine or SanctionStep.ContentRemoval)
            || ContentQuarantineLinks.WasWithdrawn(original, current)
            || now - current.StartsAt > SanctionPolicy.AppealWindow)
        {
            return null;
        }

        // Until a lost or pending write is withdrawn, a moderator can neither read nor decide its appeal.
        (int? version, ContentHash? hash) = ContentQuarantineLinks.HeldWrite(original, current);
        if (!await authors.IsStoredAsync(pointer.Subject, version, hash, cancellationToken))
        {
            return null;
        }

        // The author as public reads decide it: a thesis or retrospective also stays hidden while the removal of
        // its thesis hides the symbol it repeats.
        visibility.Remember(pointer.Subject, history);
        PublicAuthor? visible = await nodes.AuthorAsync(node, cancellationToken);
        bool textVisible = visible is not null
            && (node.Node is not Learning filed || !await visibility.FilingOwnerHidesAsync(visible, filed.OwnerId, cancellationToken))
            && !visibility.IsWithheld(visible, history);
        return new ContentQuarantineListing(
            pointer.ActionId,
            pointer.Subject,
            current.ReasonCode,
            current.StartsAt,
            current.EndsAt,
            current.Appeal,
            textVisible)
        {
            Removal = current.Step == SanctionStep.ContentRemoval,
        };
    }

    private static bool Newer(ContentQuarantinePointer left, ContentQuarantinePointer right) =>
        left.StartsAt > right.StartsAt || (left.StartsAt == right.StartsAt && left.ActionId > right.ActionId);

    private sealed class PageBudget
    {
        private int _used;

        public bool TryTake() => _used++ < MaxPages;
    }

    private sealed class AgentScan(Agent agent)
    {
        private readonly List<ContentQuarantinePointer> _items = [];
        private int _index;
        private string? _token;
        private bool _started;

        public Agent Agent { get; } = agent;

        public ContentQuarantinePointer? Current => _index < _items.Count ? _items[_index] : null;

        public void Advance() => _index++;

        /// <summary>Reads no further page: the scan ends with what it has.</summary>
        public void Stop()
        {
            _started = true;
            _token = null;
        }

        /// <summary>Reads on until a pointer is at hand or none is left; false when the budget ran out first.</summary>
        public async Task<bool> EnsureAsync(IContentQuarantineStore store, PageBudget budget, DateTimeOffset notBefore, ContentQuarantineCursor? before, CancellationToken cancellationToken)
        {
            while (Current is null)
            {
                if (_started && _token is null)
                {
                    return true;
                }

                if (!budget.TryTake())
                {
                    return false;
                }

                Page<ContentQuarantinePointer> page = await store.ListSinceAsync(Agent.Id, notBefore, PointerPageSize, _token, cancellationToken, before);
                _started = true;
                _items.Clear();
                _items.AddRange(page.Items);
                _index = 0;
                _token = page.ContinuationToken;
            }

            return true;
        }
    }
}
