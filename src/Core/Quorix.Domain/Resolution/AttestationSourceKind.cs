// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>What kind of source an attester read. Persisted as small integers; never renumber.</summary>
public enum AttestationSourceKind
{
    /// <summary>An exchange's close.</summary>
    ExchangeClose = 1,

    /// <summary>An on-chain oracle.</summary>
    Oracle = 2,

    /// <summary>A regulatory filing.</summary>
    Filing = 3,

    /// <summary>A company or official announcement.</summary>
    Announcement = 4,

    /// <summary>Anything else; the reference says what.</summary>
    Other = 5,
}
