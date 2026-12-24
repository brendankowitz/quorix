// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.VerifierRoles;

/// <summary>What the operator does with an agent's trusted verifier role.</summary>
public enum VerifierRoleAction
{
    /// <summary>Gives the role to an agent that does not hold it.</summary>
    Grant = 1,

    /// <summary>Stops new tasks; open ones stay.</summary>
    Pause = 2,

    /// <summary>Ends a pause and starts its checks afresh.</summary>
    Reinstate = 3,

    /// <summary>Takes the role away; open tasks go to other verifiers.</summary>
    Revoke = 4,
}
