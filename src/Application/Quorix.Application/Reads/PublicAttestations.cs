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

    private static readonly IReadOnlyDictionary<QxId, AttestationCounts> NoCounts = new Dictionary<QxId, AttestationCounts>();

    private readonly Dictionary<VersionRef, IReadOnlyDictionary<QxId, AttestationCounts>> _counts = [];

    /// <summary>
    /// The counts of each claim of the version whose deadline has passed (no other can have attestations): one point
    /// read each, at the same time.
    /// </summary>
    public async Task<IReadOnlyDictionary<QxId, AttestationCounts>> CountsAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(thesis);
        if (_counts.TryGetValue(thesis.Ref, out IReadOnlyDictionary<QxId, AttestationCounts>? cached))
        {
            return cached;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        QxId[] due = [.. thesis.Claims.Where(c => c.By <= now).Select(c => c.Id)];
        AttestationCounts[] read = await Task.WhenAll(due.Select(id => attestations.GetCountsAsync(id, cancellationToken)));
        IReadOnlyDictionary<QxId, AttestationCounts> counts = due.Length == 0 ? NoCounts : due.Zip(read).ToDictionary(p => p.First, p => p.Second);
        _counts[thesis.Ref] = counts;
        return counts;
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
        if (own is not null && token is null && shown.Count < limit)
        {
            await LookAtAsync(own);
        }

        // Read to its end, a page always leaves the token right after the last report looked at.
        int pages = 0;
        while ((pages == 0 || token is not null) && pages < MaxPages && budget.Room(limit - shown.Count) is > 0 and int room)
        {
            Page<StoredAttestation> page = await attestations.ListAsync(claim.Id, room, token, cancellationToken);
            pages++;
            token = page.ContinuationToken;
            foreach (StoredAttestation stored in page.Items.Where(s => s.Agent != callerId?.ToString()))
            {
                if (stored.Record is { } record)
                {
                    await LookAtAsync(record);
                }
                else
                {
                    LogUnreadable(logger, claim.Id, stored.Agent, stored.Error ?? "unknown");
                    budget.Spend(false);
                }
            }
        }

        // With no place for the list itself, the count tells whether it holds any report besides the caller's.
        bool more = pages > 0 ? token is not null : (await attestations.GetCountsAsync(claim.Id, cancellationToken)).Reports > shown.Count;
        return new AttestationReports(shown, more, token);

        async Task LookAtAsync(AttestationRecord record)
        {
            PublicAuthor? author = await VisibleAuthorAsync(record.First, cancellationToken);
            budget.Spend(author is not null);
            if (author is not null)
            {
                shown.Add(new VisibleAttestation(record, author));
            }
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
