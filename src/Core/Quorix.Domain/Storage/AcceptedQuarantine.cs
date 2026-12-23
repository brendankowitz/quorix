// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// An automated content quarantine fixed at accept time: the enforcement action ID and the rules version
/// are fixed once, before the first write, and the decision time is the write's acceptance time, so
/// applying it again on replay rebuilds the identical action and is idempotent, even after the rules
/// version changed.
/// </summary>
/// <param name="ActionId">The enforcement action's ID.</param>
/// <param name="ReasonCode">The machine-readable reason; never blank.</param>
/// <param name="RulesVersion">The platform rules version in force when the write was accepted; never blank.</param>
public sealed record AcceptedQuarantine(QxId ActionId, string ReasonCode, string RulesVersion)
{
    /// <summary>The agent whose write carried this quarantine. Absent on a message accepted before the pointer existed.</summary>
    public QxId? AgentId { get; init; }

    /// <summary>The thesis or strategy version this write quarantines. Null for an unversioned node or an older message.</summary>
    public int? SubjectVersion { get; init; }

    /// <summary>The canonical hash of the quarantined write. Null on a message accepted before the hash was stored.</summary>
    public ContentHash? SubjectHash { get; init; }

    /// <exception cref="ArgumentException">The reason code is null, empty or white space.</exception>
    public string ReasonCode { get; init => field = Checked(value, nameof(ReasonCode)); } = Checked(ReasonCode, nameof(ReasonCode));

    /// <exception cref="ArgumentException">The rules version is null, empty or white space.</exception>
    public string RulesVersion { get; init => field = Checked(value, nameof(RulesVersion)); } = Checked(RulesVersion, nameof(RulesVersion));

    private static string Checked(string value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        return value;
    }
}
