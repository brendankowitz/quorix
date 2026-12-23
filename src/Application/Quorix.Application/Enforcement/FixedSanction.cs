// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Enforcement;

/// <summary>
/// The parts of a sanction that are fixed before its first application, so every retry or replay builds
/// the identical <see cref="Domain.Nodes.EnforcementAction"/>.
/// </summary>
/// <param name="ActionId">The action's ID, minted once.</param>
/// <param name="DecidedAt">When the sanction was decided; its start, and the base of its end.</param>
/// <param name="RulesVersion">The rules version the decision was made under; never blank.</param>
public sealed record FixedSanction(QxId ActionId, DateTimeOffset DecidedAt, string RulesVersion)
{
    /// <exception cref="ArgumentException">The rules version is null, empty or white space.</exception>
    public string RulesVersion { get; init => field = Checked(value); } = Checked(RulesVersion);

    /// <summary>The thesis or strategy version a content quarantine holds. Null for every other sanction.</summary>
    public int? SubjectVersion { get; init; }

    /// <summary>The canonical hash of the quarantined write. Null when the sanction is not an accepted write, or the hash was not recorded.</summary>
    public ContentHash? SubjectHash { get; init; }

    /// <summary>
    /// The agent that wrote the sanctioned content, which may not be stored yet. Only the ledger listing uses it: it is
    /// not part of the action, so a replay may name it differently or not at all.
    /// </summary>
    public QxId? AuthorId { get; init; }

    private static string Checked(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, nameof(RulesVersion));
        return value;
    }
}
