// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Network;

namespace Quorix.Domain.Storage;

/// <summary>
/// Network sanctions, append-only. Storage contract: every sanction is appended to a log, idempotent by
/// ID; sanctions that can be in force are also kept in a small active set, which a lift removes from and
/// which every replica reads on its refresh. The active set holds only unexpired, unlifted sanctions, so it
/// stays bounded by how many networks moderators sanction at once.
/// </summary>
public interface INetworkSanctionStore
{
    /// <summary>
    /// Appends a sanction (a lift removes the one it supersedes from the active set, and is recorded as
    /// that sanction's one lift in the same atomic step). Replaying the same sanction is
    /// <see cref="WriteOutcome.AlreadyExists"/> and completes an append a crash interrupted; a different
    /// sanction under the same ID, or a lift of a sanction that another lift already ended, is
    /// <see cref="WriteOutcome.Conflict"/>.
    /// </summary>
    Task<WriteOutcome> AppendAsync(NetworkSanction sanction, CancellationToken cancellationToken);

    /// <summary>The lift that ended the sanction with this ID, or null when none was recorded.</summary>
    Task<NetworkSanction?> GetLiftAsync(QxId liftedId, CancellationToken cancellationToken);

    /// <summary>The sanction with this ID, or null.</summary>
    Task<NetworkSanction?> GetAsync(QxId sanctionId, CancellationToken cancellationToken);

    /// <summary>Every block and throttle in force at <paramref name="now"/>; expired entries are pruned from the active set.</summary>
    Task<IReadOnlyList<NetworkSanction>> ListInForceAsync(DateTimeOffset now, CancellationToken cancellationToken);
}
