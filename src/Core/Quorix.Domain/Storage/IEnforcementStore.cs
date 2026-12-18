// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>Sanctions and appeals, append-only.</summary>
public interface IEnforcementStore
{
    /// <summary>Appends an action. Idempotent by action ID; never updates or deletes.</summary>
    Task<WriteOutcome> AppendAsync(EnforcementAction action, CancellationToken cancellationToken);

    /// <summary>Actions against a subject, newest first.</summary>
    Task<IReadOnlyList<EnforcementAction>> ListAsync(NodeRef subject, CancellationToken cancellationToken);
}
