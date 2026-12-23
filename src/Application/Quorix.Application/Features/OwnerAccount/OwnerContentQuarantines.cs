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
/// One page of an owner's content quarantines, merged across its agents and newest first. The account page also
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

    public async Task<OwnerContentQuarantinePage> ReadAsync(
        IReadOnlyList<Agent> mine,
        QxId? after,
        CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset notBefore = now - SanctionPolicy.AppealWindow;
        PageBudget budget = new();
        AgentScan[] scans = [.. mine.Select(agent => new AgentScan(agent))];
        List<ContentQuarantineListing> shown = [];
        QxId? examined = null;
        int checkedPointers = 0;
        bool itemsMissing = false;

        while (shown.Count < PageSize && checkedPointers < MaxExamined)
        {
            AgentScan? next = null;
            foreach (AgentScan scan in scans)
            {
                await EnsureAsync(scan);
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
            examined = chosen.ActionId;
            next.Advance();
            try
            {
                if (await TryListAsync(next.Agent, chosen, now, cancellationToken) is { } listing)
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

        // Stopped by the page size or by the pointer limit: an older page is offered only when a pointer remains.
        foreach (AgentScan scan in scans)
        {
            await EnsureAsync(scan);
            if (scan.Current is not null)
            {
                return new OwnerContentQuarantinePage(shown, examined, itemsMissing);
            }
        }

        return new OwnerContentQuarantinePage(shown, null, itemsMissing);

        // A scan that fails on its own data, or finds the page budget used up, ends there.
        async Task EnsureAsync(AgentScan scan)
        {
            try
            {
                await scan.EnsureAsync(quarantines, budget, notBefore, after, cancellationToken);
            }
            catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
            {
                itemsMissing = true;
                scan.Stop();
                LogScanFailed(logger, new NodeRef(NodeType.Agent, scan.Agent.Id).ToString(), exception);
            }
        }
    }

    [LoggerMessage(EventId = 3051, Level = LogLevel.Error, Message = "Owner account: content quarantine {Action} on {Subject} failed on its own data; left off the list, which says it is incomplete.")]
    private static partial void LogQuarantineFailed(ILogger logger, string action, string subject, Exception exception);

    [LoggerMessage(EventId = 3052, Level = LogLevel.Error, Message = "Owner account: the content quarantines of {Agent} could not all be read; the list says it is incomplete.")]
    private static partial void LogScanFailed(ILogger logger, string agent, Exception exception);

    private async Task<ContentQuarantineListing?> TryListAsync(Agent agent, ContentQuarantinePointer pointer, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await nodes.GetAsync(pointer.Subject, cancellationToken) is not { } node || node.AuthorAgentId != agent.Id)
        {
            return null;
        }

        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, pointer.Subject, cancellationToken);
        if (ContentQuarantineLinks.Original(history, pointer.ActionId) is not { } original
            || ContentQuarantineLinks.Current(history, pointer.ActionId) is not { } current
            || current.Step != SanctionStep.ContentQuarantine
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

        PublicAuthor? visible = await visibility.AuthorAsync(agent.Id, cancellationToken);
        bool textVisible = visible is not null
            && (node.Node is not Learning filed || !await visibility.FilingOwnerHidesAsync(visible, filed.OwnerId, cancellationToken))
            && !await visibility.IsWithheldAsync(pointer.Subject, visible, cancellationToken);
        return new ContentQuarantineListing(
            pointer.ActionId,
            pointer.Subject,
            current.ReasonCode,
            current.StartsAt,
            current.EndsAt,
            current.Appeal,
            textVisible);
    }

    private static bool Newer(ContentQuarantinePointer left, ContentQuarantinePointer right) => left.ActionId > right.ActionId;

    private sealed class PageBudget
    {
        private int _used;

        public void Take()
        {
            if (_used >= MaxPages)
            {
                throw new InvalidOperationException("Reading the content quarantines used the storage-page budget.");
            }

            _used++;
        }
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

        public async Task EnsureAsync(IContentQuarantineStore store, PageBudget budget, DateTimeOffset notBefore, QxId? before, CancellationToken cancellationToken)
        {
            while (Current is null)
            {
                if (_started && _token is null)
                {
                    return;
                }

                budget.Take();
                Page<ContentQuarantinePointer> page = await store.ListSinceAsync(Agent.Id, notBefore, PointerPageSize, _token, cancellationToken, before);
                _started = true;
                _items.Clear();
                _items.AddRange(page.Items);
                _index = 0;
                _token = page.ContinuationToken;
                if (_items.Count > 0 || _token is null)
                {
                    return;
                }
            }
        }
    }
}
