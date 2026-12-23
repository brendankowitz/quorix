// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;

using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Attestations as readers may see them (Amendment A1, section 4.3). The one place that decides who sees the reports:
/// the counts are for everyone; a report's value, source, time and author are for a caller that has attested to the claim
/// and, once the claim is official or its window has closed, for everyone. Every read that shows a report goes through
/// <see cref="ReportsAsync"/>. Scoped; caches the counts for the request.
/// </summary>
public sealed partial class PublicAttestations(
    IAttestationStore attestations, ReadVisibility visibility, AttestationOptions options, TimeProvider timeProvider, ILogger<PublicAttestations> logger)
{
    // Pages, short ones included, read for one claim's reports.
    private const int MaxPages = 5;

    private readonly Dictionary<QxId, AttestationCounts> _counts = [];

    /// <summary>
    /// The counts of each of <paramref name="claims"/> whose deadline has passed (no other can have attestations): one
    /// point read each, at the same time, and none for a claim the request has read before.
    /// </summary>
    public async Task<IReadOnlyDictionary<QxId, AttestationCounts>> CountsAsync(IEnumerable<Claim> claims, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claims);
        DateTimeOffset now = timeProvider.GetUtcNow();
        QxId[] due = [.. claims.Where(c => c.By <= now).Select(c => c.Id).Distinct()];
        QxId[] unread = [.. due.Where(id => !_counts.ContainsKey(id))];
        AttestationCounts[] read = await Task.WhenAll(unread.Select(id => attestations.GetCountsAsync(id, cancellationToken)));
        foreach ((QxId id, AttestationCounts counts) in unread.Zip(read))
        {
            _counts[id] = counts;
        }

        return due.ToDictionary(id => id, id => _counts[id]);
    }

    /// <summary>True once the reports are public: the claim is official, or its window has closed.</summary>
    public bool ArePublic(Claim claim, ClaimResolution? resolution) =>
        (resolution is not null && AttestationLedger.IsOfficial(resolution)) || timeProvider.GetUtcNow() >= options.ClosesAt(claim);

    /// <summary>
    /// A page of the claim's reports, the caller's own first, or null when the caller may not see them. A null
    /// <paramref name="callerId"/> is an anonymous reader. It lists at most this claim's share of what
    /// <paramref name="budget"/> has left, for itself and the <paramref name="claimsLeft"/> - 1 claims after it. A report
    /// whose agent may not be shown (banned), or that was filed under an owner that is banned now, whoever owns the agent
    /// since, is left out; it takes no place on the list, but it is one of the reports the budget lets a request look at.
    /// A history that cannot be read is logged and treated the same way, the caller's own included.
    /// Histories are read a page at a time, each no larger than the places left, so what is not hidden is not read in vain.
    /// The list ends early at a report whose words the answer has no room for; the token then goes on with that one.
    /// </summary>
    /// <param name="claim">The claim.</param>
    /// <param name="resolution">Its verdict, if any.</param>
    /// <param name="callerId">The reader.</param>
    /// <param name="budget">What the request may still list and look at; the call spends from it.</param>
    /// <param name="claimsLeft">The claims of the request still to be read, this one included.</param>
    /// <param name="token">An earlier page's <see cref="AttestationReports.NextToken"/> for the claim, to go on after it.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="ArgumentException">The token is not one of this claim's.</exception>
    public async Task<AttestationReports?> ReportsAsync(
        Claim claim, ClaimResolution? resolution, QxId? callerId, ReportBudget budget, int claimsLeft, string? token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(budget);
        AttestationRecord? own = callerId is { } caller ? await OwnAsync(claim.Id, caller, cancellationToken) : null;
        if (own is null && !ArePublic(claim, resolution))
        {
            return null;
        }

        int limit = budget.Share(claimsLeft);
        List<VisibleAttestation> shown = [];
        bool full = own is not null && token is null && budget.Room(limit) > 0 && !await TryListAsync(own);

        // Read to its end, a page always leaves the token right after the last report looked at.
        int pages = 0;
        while ((pages == 0 || token is not null) && pages < MaxPages && budget.Room(limit - shown.Count) is > 0 and int room)
        {
            string? from = token;
            Page<StoredAttestation> page = await attestations.ListAsync(claim.Id, room, from, cancellationToken);
            pages++;
            token = page.ContinuationToken;
            int done = 0;
            foreach (StoredAttestation stored in page.Items)
            {
                bool callers = stored.Agent == callerId?.ToString();
                if (stored.Record is { } record)
                {
                    full = !callers && !await TryListAsync(record);
                }
                else if (!callers)
                {
                    LogUnreadable(logger, claim.Id, stored.Agent, stored.Error ?? "unknown");
                    budget.Spend(false);
                }

                if (full)
                {
                    break;
                }

                done++;
            }

            // The store gives a position only at the end of a page, so one that ends right before the report left out is read.
            if (full)
            {
                token = done == 0 ? from : (await attestations.ListAsync(claim.Id, done, from, cancellationToken)).ContinuationToken;
            }
        }

        // With no place for the list itself, the count tells whether it holds any report besides the caller's.
        bool more = full || (pages > 0 ? token is not null : (await CountsAsync([claim], cancellationToken)).GetValueOrDefault(claim.Id) is { } counts && counts.Reports > shown.Count);
        return new AttestationReports(shown, more, token);

        // False for a report that may be shown and that the answer has no room for.
        async Task<bool> TryListAsync(AttestationRecord record)
        {
            PublicAuthor? author = await VisibleAuthorAsync(record.First, cancellationToken);
            bool fits = author is null || budget.TryFit(record);
            budget.Spend(author is not null && fits);
            if (author is not null && fits)
            {
                shown.Add(new VisibleAttestation(record, author));
            }

            return fits;
        }
    }

    private async Task<AttestationRecord?> OwnAsync(QxId claimId, QxId caller, CancellationToken cancellationToken)
    {
        try
        {
            return await attestations.GetAsync(claimId, caller, cancellationToken);
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogUnreadable(logger, claimId, caller.ToString(), exception.GetType().Name);
            return null;
        }
    }

    // As learning evidence (LearningEvidenceReader): the agent's standing says nothing about an owner that no longer owns it.
    private async Task<PublicAuthor?> VisibleAuthorAsync(Attestation report, CancellationToken cancellationToken) =>
        await visibility.AuthorAsync(report.AgentId, cancellationToken) is { } author
        && (author.Agent.OwnerId == report.OwnerId || !await visibility.IsOwnerBannedAsync(report.OwnerId, cancellationToken))
            ? author
            : null;

    [LoggerMessage(EventId = 3097, Level = LogLevel.Error, Message = "The stored attestation of agent {AgentId} to claim {ClaimId} cannot be read ({Error}), so it is left out of the claim's reports.")]
    private static partial void LogUnreadable(ILogger logger, QxId claimId, string agentId, string error);
}
