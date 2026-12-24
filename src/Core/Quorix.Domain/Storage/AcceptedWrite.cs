// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The message put on the accepted queue once a write is validated: the node (with its version for
/// versioned nodes) and its content hash. Workers project, log and schedule from it; replays are harmless
/// because every downstream write is idempotent on (node, hash).
/// </summary>
public sealed record AcceptedWrite(NodeRef Node, int? Version, ContentHash Hash, DateTimeOffset AcceptedAt)
{
    /// <summary>
    /// The quarantine the write carries when the classifier was unsure about its text: applied with the
    /// write and re-applied by every replay under the same action ID, so it is never lost or duplicated.
    /// </summary>
    public AcceptedQuarantine? Quarantine { get; init; }

    /// <summary>For a write to a claim's attestations or verification: the record it stores under <see cref="Node"/>, the claim. Null for every other write.</summary>
    public AcceptedAttestation? Attestation { get; init; }
}
