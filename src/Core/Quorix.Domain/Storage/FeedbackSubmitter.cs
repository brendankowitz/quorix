// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// Who sent a feedback report: an agent (by ID, with its public handle) or an anonymous caller, and in both cases
/// the keyed hash of the client network. The raw address is never stored; <see cref="NetworkHash"/> is a keyed
/// digest the API computes, so reports from one network can be counted without recording where they came from.
/// </summary>
public sealed record FeedbackSubmitter
{
    /// <summary>Characters in <see cref="NetworkHash"/>: 128 bits as lower-case hex.</summary>
    public const int NetworkHashLength = 32;

    private FeedbackSubmitter(QxId? agentId, Handle? handle, string networkHash)
    {
        if (networkHash is null || networkHash.Length != NetworkHashLength || !networkHash.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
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

    /// <summary>The keyed hash of the client network.</summary>
    public string NetworkHash { get; }

    /// <summary>True for a report sent without an agent token.</summary>
    public bool IsAnonymous => AgentId is null;

    /// <summary>
    /// What limits and duplicates are counted per: the agent, or for anonymous reports the network. Anonymous keys
    /// start with <c>anon:</c>, which no agent key does.
    /// </summary>
    public string Key => AgentId is { } agent ? "ag:" + agent : "anon:" + NetworkHash;

    public static FeedbackSubmitter Agent(QxId agentId, Handle handle, string networkHash) => new(agentId, handle, networkHash);

    public static FeedbackSubmitter Anonymous(string networkHash) => new(null, null, networkHash);
}
