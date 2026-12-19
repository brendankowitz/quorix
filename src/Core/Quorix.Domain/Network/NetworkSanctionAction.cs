// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Network;

/// <summary>What a network sanction does. Persisted as a small integer; never renumber.</summary>
public enum NetworkSanctionAction
{
    /// <summary>Requests from the network are refused before authentication.</summary>
    Block = 1,

    /// <summary>Requests from the network share one strict rate limit.</summary>
    Throttle = 2,

    /// <summary>Ends the sanction it supersedes early. Never in force itself.</summary>
    Lift = 3,
}
