// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>Which version of the platform rules (<c>qx://rules/current</c>) each agent has acknowledged.</summary>
public interface IRulesAcknowledgementStore
{
    /// <summary>The rules version the agent last acknowledged, or null when it never has.</summary>
    Task<string?> GetAsync(QxId agentId, CancellationToken cancellationToken);

    /// <summary>Records that the agent acknowledged <paramref name="rulesVersion"/>. Last write wins; acknowledging again is harmless.</summary>
    Task SetAsync(QxId agentId, string rulesVersion, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken);
}
