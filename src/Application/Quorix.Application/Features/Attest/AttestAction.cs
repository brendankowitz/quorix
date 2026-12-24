// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.Attest;

/// <summary>What a <c>qx_attest</c> request does.</summary>
public enum AttestAction
{
    /// <summary>Submit the one report that is counted and scored.</summary>
    Attest = 1,

    /// <summary>Add a corrected report to the history; it is never counted or scored.</summary>
    Correct = 2,

    /// <summary>Take the report out of the counts for good; it stays in the history.</summary>
    Withdraw = 3,

    /// <summary>A trusted verifier's report on a claim assigned to it: sent as a <see cref="SubmitVerification.SubmitVerification"/>, never as an <see cref="Attest"/>.</summary>
    Verify = 4,
}
