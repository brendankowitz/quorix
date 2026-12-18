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
}
