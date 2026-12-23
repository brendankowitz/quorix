// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Domain.Storage;

/// <summary>
/// Which part of a claim's attestations an accepted write stores: the write's node is the claim, and the agent and entry
/// name the one record under it, so a replay reads that agent's history only.
/// </summary>
/// <param name="AgentId">The attester.</param>
/// <param name="Entry">
/// <see cref="ReportEntry"/>, the number of a correction (from 1, at most <see cref="AttestationRecord.MaxCorrections"/>)
/// or <see cref="WithdrawalEntry"/>.
/// </param>
public sealed record AcceptedAttestation(QxId AgentId, int Entry)
{
    /// <summary>The first report.</summary>
    public const int ReportEntry = 0;

    /// <summary>The withdrawal.</summary>
    public const int WithdrawalEntry = -1;

    // Every whole number between these names a record; a kind of record added later takes the next number below.
    private const int LowestEntry = WithdrawalEntry;
    private const int HighestEntry = AttestationRecord.MaxCorrections;

    /// <exception cref="ArgumentOutOfRangeException">The entry names no record.</exception>
    public int Entry { get; init => field = Checked(value, nameof(Entry)); } = Checked(Entry, nameof(Entry));

    private static int Checked(int entry, string name)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(entry, LowestEntry, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(entry, HighestEntry, name);
        return entry;
    }
}
