// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>Reports, append-only.</summary>
public interface IReportStore
{
    /// <summary>Appends a report. Idempotent by report ID; never updates or deletes.</summary>
    Task<WriteOutcome> AddAsync(ContentReport report, CancellationToken cancellationToken);

    /// <summary>Reports against a target, newest first.</summary>
    Task<Page<ContentReport>> ListAsync(NodeRef target, int limit, string? continuationToken, CancellationToken cancellationToken);

    /// <summary>
    /// One page of every stored report, in no set order, for the moderation-queue rebuild. A page may be empty
    /// while a token is still returned. Not used by a request.
    /// </summary>
    Task<Page<ContentReport>> ListAllAsync(int limit, string? continuationToken, CancellationToken cancellationToken);
}
