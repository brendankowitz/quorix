// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>What the resolution job found the last time it looked at a claim it could not settle.</summary>
public enum ClaimCheckResult
{
    /// <summary>A source covers the claim, but has not published the data its deadline needs yet.</summary>
    AwaitingData = 1,

    /// <summary>No enabled source covers the claim's instrument and metric (Amendment A1: it stays unverified).</summary>
    NotCovered = 2,
}
