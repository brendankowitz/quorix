// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>The append-only Merkle transparency log of accepted objects' canonical-JSON hashes.</summary>
public interface ITransparencyLog
{
    /// <summary>
    /// Appends the hash of an accepted object. Idempotent on (node, version, hash): appending the same
    /// leaf again returns the existing entry rather than adding a second one.
    /// </summary>
    Task<TransparencyLogEntry> AppendAsync(NodeRef node, int? version, ContentHash hash, DateTimeOffset appendedAt, CancellationToken cancellationToken);

    /// <summary>
    /// Appends a group of hashes as one write (the log writer groups what arrived in a short interval).
    /// Each leaf is idempotent exactly as in the single append; a leaf repeated within the group is
    /// appended once. Returns one entry per input leaf, in input order. Indexes are unique and, for one
    /// writer, increase in append order; they are not contiguous.
    /// </summary>
    Task<IReadOnlyList<TransparencyLogEntry>> AppendAsync(IReadOnlyList<TransparencyLogLeaf> leaves, DateTimeOffset appendedAt, CancellationToken cancellationToken);

    /// <summary>
    /// The leaves recorded for one version of a node (<paramref name="version"/> null for an unversioned node),
    /// lowest index first; empty when none is. Normally one leaf; more only if different hashes were appended
    /// for the same version (the log keeps every one, and readers compare the hash with the stored object).
    /// </summary>
    Task<IReadOnlyList<TransparencyLogEntry>> FindAsync(NodeRef node, int? version, CancellationToken cancellationToken);
}
