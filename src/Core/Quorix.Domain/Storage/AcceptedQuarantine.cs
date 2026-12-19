// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// An automated content quarantine fixed at accept time: the enforcement action ID is minted once, before
/// the first write, so applying it again on replay is idempotent.
/// </summary>
/// <param name="ActionId">The enforcement action's ID.</param>
/// <param name="ReasonCode">The machine-readable reason; never blank.</param>
public sealed record AcceptedQuarantine(QxId ActionId, string ReasonCode)
{
    /// <exception cref="ArgumentException">The reason code is null, empty or white space.</exception>
    public string ReasonCode { get; init => field = Checked(value); } = Checked(ReasonCode);

    private static string Checked(string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode, nameof(ReasonCode));
        return reasonCode;
    }
}
