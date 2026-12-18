// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Endorsements: one per agent per target.</summary>
public interface IEndorsementStore
{
    /// <summary>Insert-if-absent on (target, agent). Returns false when the agent already endorsed the target.</summary>
    Task<bool> TryAddAsync(Endorsement endorsement, CancellationToken cancellationToken);

    /// <summary>All endorsements of a target, including expired ones (callers filter with <see cref="Endorsement.IsActiveAt"/>).</summary>
    Task<IReadOnlyList<Endorsement>> ListAsync(NodeRef target, CancellationToken cancellationToken);
}
