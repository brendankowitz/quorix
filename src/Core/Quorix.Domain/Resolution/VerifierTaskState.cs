// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Resolution;

/// <summary>Where one verifier's task stands. Persisted as small integers; never renumber.</summary>
public enum VerifierTaskState
{
    /// <summary>Waiting for the report.</summary>
    Open = 1,

    /// <summary>Reported in time.</summary>
    Reported = 2,

    /// <summary>The deadline passed without a report: a no-show.</summary>
    Missed = 3,

    /// <summary>Taken back: the verifier lost its role or standing, or the claim was settled. Not a no-show.</summary>
    Cancelled = 4,
}
