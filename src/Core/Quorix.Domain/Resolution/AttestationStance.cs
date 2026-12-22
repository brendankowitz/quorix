// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>What an attester says of a claim's outcome (Amendment A1, section 4.2). Persisted as small integers; never renumber.</summary>
public enum AttestationStance
{
    /// <summary>The claim came true.</summary>
    Confirm = 1,

    /// <summary>The claim did not come true.</summary>
    Dispute = 2,
}
