// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Application.Writes;

/// <summary>
/// One accepted write, ready to commit: the node's identity and content hash (fixed before any
/// storage call), the home-partition write and the projection work.
/// </summary>
/// <param name="Node">The node.</param>
/// <param name="Version">Its version, for versioned nodes.</param>
/// <param name="Hash">Its canonical-JSON hash.</param>
/// <param name="AcceptedAt">Acceptance time.</param>
/// <param name="WriteHome">The atomic home-partition write; idempotent on (ID, hash).</param>
/// <param name="Project">Edges, schedules and other projections; idempotent.</param>
public sealed record PendingWrite(
    NodeRef Node,
    int? Version,
    ContentHash Hash,
    DateTimeOffset AcceptedAt,
    Func<CancellationToken, Task<WriteOutcome>> WriteHome,
    Func<CancellationToken, Task> Project)
{
    /// <summary>Nodes created inside this one, such as a thesis's claims and evidence; returned in the receipt.</summary>
    public ImmutableArray<NodeRef> Children { get; init => field = value.IsDefault ? [] : value; } = [];

    /// <summary>For a write to a claim's attestations or verification, the record it stores under <see cref="Node"/>, the claim.</summary>
    public AcceptedAttestation? Attestation { get; init; }

    /// <summary>The agent writing the node, recorded on a quarantine so the account page can find it.</summary>
    public QxId? AuthorAgentId { get; init; }
}
