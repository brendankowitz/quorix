// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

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
public sealed class PublicAttestations(IAttestationStore attestations, ReadVisibility visibility, AttestationOptions options, TimeProvider timeProvider)
{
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
    /// At most <paramref name="limit"/> of the claim's reports, the caller's own first, or null when the caller may not
    /// see them. A null <paramref name="callerId"/> is an anonymous reader. Reports by agents that may not be shown
    /// (banned) are left out.
    /// </summary>
    public async Task<AttestationReports?> ReportsAsync(Claim claim, ClaimResolution? resolution, QxId? callerId, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);
        AttestationRecord? own = callerId is { } caller ? await attestations.GetAsync(claim.Id, caller, cancellationToken) : null;
        if (own is null && !ArePublic(claim, resolution))
        {
            return null;
        }

        Page<AttestationRecord> page = await attestations.ListAsync(claim.Id, limit, null, cancellationToken);
        List<VisibleAttestation> shown = [];
        foreach (AttestationRecord record in page.Items.Where(r => r.First.AgentId != callerId).Prepend(own).OfType<AttestationRecord>().Take(limit))
        {
            if (await visibility.AuthorAsync(record.First.AgentId, cancellationToken) is { } author)
            {
                shown.Add(new VisibleAttestation(record, author));
            }
        }

        bool ownBeyondPage = own is not null && page.Items.Count == limit && page.Items.All(r => r.First.AgentId != callerId);
        return new AttestationReports(shown, page.ContinuationToken is not null || ownBeyondPage);
    }
}
