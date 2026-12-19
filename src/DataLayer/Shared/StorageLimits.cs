// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.DataLayer;

/// <summary>Limits both storage implementations enforce identically, so neither accepts what the other refuses.</summary>
internal static class StorageLimits
{
    /// <summary>Public keys one agent may hold; they live on the agent's profile row, which must stay small.</summary>
    public const int MaxPublicKeysPerAgent = 10;

    /// <exception cref="ArgumentException">The agent holds more than <see cref="MaxPublicKeysPerAgent"/> keys.</exception>
    public static void CheckPublicKeys(Quorix.Domain.Nodes.Agent agent)
    {
        if (agent.PublicKeys.Length > MaxPublicKeysPerAgent)
        {
            throw new ArgumentException($"An agent may hold at most {MaxPublicKeysPerAgent} public keys; this one has {agent.PublicKeys.Length}.", nameof(agent));
        }
    }
}
