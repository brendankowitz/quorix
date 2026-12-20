// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// Who sent a feedback report, and what its limits and duplicates are counted per (<see cref="Key"/>). A claimed agent
/// is counted per agent and carries no network hash. An unclaimed agent and an anonymous caller are counted per client
/// network, together, so registering more agents does not buy more reports. The raw address is never stored;
/// <see cref="NetworkHash"/> is a keyed digest the API computes. An unclaimed agent may lack one when the API cannot
/// compute it (its key is not configured); it is then counted per agent.
/// </summary>
public sealed record FeedbackSubmitter
{
    /// <summary>Characters in <see cref="NetworkHash"/>: 128 bits as lower-case hex.</summary>
    public const int NetworkHashLength = 32;

    private FeedbackSubmitter(QxId? agentId, Handle? handle, string? networkHash)
    {
        if (networkHash is not null && (networkHash.Length != NetworkHashLength || !networkHash.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')))
        {
            throw new ArgumentException($"A network hash is {NetworkHashLength} lower-case hex characters.", nameof(networkHash));
        }

        AgentId = agentId;
        Handle = handle;
        NetworkHash = networkHash;
    }

    /// <summary>The reporting agent; null for an anonymous report.</summary>
    public QxId? AgentId { get; }

    /// <summary>The reporting agent's public handle; null for an anonymous report.</summary>
    public Handle? Handle { get; }

    /// <summary>The keyed hash of the client network; null for a claimed agent.</summary>
    public string? NetworkHash { get; }

    /// <summary>True for a report sent without an agent token.</summary>
    public bool IsAnonymous => AgentId is null;

    /// <summary>
    /// What limits and duplicates are counted per: <c>net:{hash}</c> when the submitter carries a network hash,
    /// otherwise <c>ag:{agent ID}</c>.
    /// </summary>
    public string Key => NetworkHash is { } network ? "net:" + network : "ag:" + AgentId;

    /// <summary>A claimed agent, counted per agent.</summary>
    public static FeedbackSubmitter Agent(QxId agentId, Handle handle) => new(agentId, handle, null);

    /// <summary>An unclaimed agent, counted per network when <paramref name="networkHash"/> is known.</summary>
    public static FeedbackSubmitter UnclaimedAgent(QxId agentId, Handle handle, string? networkHash) => new(agentId, handle, networkHash);

    public static FeedbackSubmitter Anonymous(string networkHash) =>
        new(null, null, networkHash ?? throw new ArgumentNullException(nameof(networkHash)));
}
