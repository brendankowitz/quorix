// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Application.Appeals;
using Quorix.Application.Features.Jobs;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Enforcement;

/// <summary>Writes an original enforcement action's row in the ledger listing. Repeating it is a no-op.</summary>
public sealed partial class EnforcementLister(
    IEnforcementListStore list,
    IAgentStore agents,
    ContentAuthors authors,
    EnforcementListOrder order,
    ILogger<EnforcementLister> logger)
{
    /// <summary>
    /// How long before an action its agent must have been claimed for the owner to be recorded. A claim is dated when its
    /// request starts and binds the owner before it ends. A request is stopped after 60 seconds at most, so this covers it
    /// and any difference between the clocks of two replicas.
    /// </summary>
    public static readonly TimeSpan ClaimMargin = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Lists <paramref name="action"/> for a sanction being applied. A storage fault is thrown, so a retry completes both.
    /// A damaged order key is logged and the row left out: a retry would not repair it, and a sanction matters more than
    /// its place in a list. The rebuild adds the row once the key is restored.
    /// </summary>
    public async Task ListForSanctionAsync(EnforcementAction action, QxId? authorId, CancellationToken cancellationToken)
    {
        try
        {
            await list.TryAddAsync(await EntryAsync(action, authorId, cancellationToken), cancellationToken);
        }
        catch (EnforcementListKeyDamagedException exception)
        {
            LogNotListed(logger, new NodeRef(NodeType.EnforcementAction, action.Id).ToString(), exception.GetType().Name);
        }
    }

    /// <summary>The row that lists <paramref name="action"/>, for the caller to write; storage dates it when it does. A storage fault or a damaged order key is thrown.</summary>
    /// <param name="action">The action; one that supersedes another is never listed.</param>
    /// <param name="authorId">The agent that wrote the content, when the caller knows it: a quarantine is applied before its content is stored.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<EnforcementListEntry> EntryAsync(EnforcementAction action, QxId? authorId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (action.Supersedes is not null)
        {
            throw new ArgumentException("Only an original action is listed; the read follows what superseded it.", nameof(action));
        }

        EnforcementListPlace place = await order.PlaceAsync(action.Id, action.StartsAt, cancellationToken);
        QxId? ownerId = await OwnerAsync(action, authorId, cancellationToken);
        return new EnforcementListEntry(place.ListingId, place.Tiebreak, action.Id, action.Subject, action.Step, ownerId, ListedAt: null);
    }

    // An owner that cannot be told is recorded as null, which can only make the ledger show less. A damaged profile
    // must not stop the sanction itself.
    private async Task<QxId?> OwnerAsync(EnforcementAction action, QxId? authorId, CancellationToken cancellationToken)
    {
        if (action.Subject.Type == NodeType.Owner)
        {
            return action.Subject.Id;
        }

        try
        {
            QxId? agentId = action.Subject.Type == NodeType.Agent ? action.Subject.Id : authorId ?? await authors.ReadAsync(action.Subject, cancellationToken);
            Agent? agent = agentId is { } id ? (await agents.GetAsync(id, cancellationToken))?.Value : null;

            // Claimed since, or at about the same time: the action may have been under another owner, or none.
            return agent?.ClaimedAt <= action.StartsAt - ClaimMargin ? agent.OwnerId : null;
        }
        catch (Exception exception) when (JobFailures.IsItemFailure(exception, cancellationToken))
        {
            LogOwnerUnknown(logger, new NodeRef(NodeType.EnforcementAction, action.Id).ToString(), exception.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(EventId = 3122, Level = LogLevel.Error, Message = "Enforcement ledger: the order key is damaged ({Failure}), so action {Action} is applied but not listed. Restore the key, then run enforcement-list-rebuild.")]
    private static partial void LogNotListed(ILogger logger, string action, string failure);

    [LoggerMessage(EventId = 3120, Level = LogLevel.Error, Message = "Enforcement ledger: the owner behind action {Action} cannot be read ({Failure}); it is listed without one, so its details may stay withheld.")]
    private static partial void LogOwnerUnknown(ILogger logger, string action, string failure);
}
