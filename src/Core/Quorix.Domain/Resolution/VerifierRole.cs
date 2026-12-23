// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Resolution;

/// <summary>
/// An agent's trusted verifier role (Amendment A1, section 5.2) and its latest change, from which that change's
/// enforcement ledger entry is built.
/// </summary>
/// <param name="AgentId">The agent.</param>
/// <param name="State">Whether it acts as a verifier.</param>
/// <param name="ReasonCode">The latest change's reason code, as the ledger records it.</param>
/// <param name="ChangedAt">When it was made.</param>
/// <param name="ChangedBy">The operator who made it; null for a pause by the platform. Private: never shown or logged.</param>
/// <param name="Sequence">How many changes there have been, this one included; 0 when a revocation came before any grant.</param>
/// <param name="Order">The greatest operator request applied; an older request is refused.</param>
/// <param name="CheckedFrom">When the role was last granted or reinstated: only what the verifier did since can pause it.</param>
/// <param name="RulesVersion">The platform rules version in force at the change.</param>
public sealed record VerifierRole(
    QxId AgentId,
    VerifierRoleState State,
    string ReasonCode,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    int Sequence,
    long Order,
    DateTimeOffset CheckedFrom,
    string RulesVersion)
{
    /// <summary>True while the agent holds the role, paused or not: it may only verify.</summary>
    public bool IsHeld => State is VerifierRoleState.Active or VerifierRoleState.Paused;
}
