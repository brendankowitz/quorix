// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Attest;

/// <summary>The caller's own attestation after the request. It says nothing about other attesters.</summary>
/// <param name="Claim">The claim.</param>
/// <param name="Action">What was asked.</param>
/// <param name="Created">True when this request stored something; false when it repeated what is stored.</param>
/// <param name="AttestedAt">When the first report was accepted.</param>
/// <param name="Corrections">Corrections stored.</param>
/// <param name="WithdrawnAt">When it was withdrawn, or null.</param>
public sealed record AttestationRecorded(NodeRef Claim, AttestAction Action, bool Created, DateTimeOffset AttestedAt, int Corrections, DateTimeOffset? WithdrawnAt)
{
    /// <summary>
    /// The answer to the request that stored <paramref name="entry"/> (<see cref="AcceptedAttestation.Entry"/>), from any
    /// later state of the agent's <paramref name="history"/>: what was stored after it is left out, so a request resumed
    /// after a crash gets the answer its first attempt would have had.
    /// </summary>
    public static AttestationRecorded Stored(AttestationRecord history, int entry)
    {
        ArgumentNullException.ThrowIfNull(history);
        NodeRef claim = new(NodeType.Claim, history.First.ClaimId);
        return entry switch
        {
            AcceptedAttestation.ReportEntry => new(claim, AttestAction.Attest, true, history.First.AttestedAt, 0, null),
            AcceptedAttestation.WithdrawalEntry => new(claim, AttestAction.Withdraw, true, history.First.AttestedAt, history.Corrections.Length, history.WithdrawnAt),
            _ => new(claim, AttestAction.Correct, true, history.First.AttestedAt, entry, null),
        };
    }
}
