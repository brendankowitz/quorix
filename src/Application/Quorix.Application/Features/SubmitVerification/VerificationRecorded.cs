// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Features.SubmitVerification;

/// <summary>The caller's own report after the request. It says nothing about the other verifier.</summary>
/// <param name="Claim">The claim.</param>
/// <param name="Created">True when this request stored the report; false when it repeated the one stored.</param>
/// <param name="ReportedAt">When the report was accepted.</param>
public sealed record VerificationRecorded(NodeRef Claim, bool Created, DateTimeOffset ReportedAt)
{
    /// <summary>The answer to the request that stored the agent's report, from any later state of the <paramref name="verification"/>.</summary>
    public static VerificationRecorded Stored(VerifierCase verification, QxId agentId)
    {
        ArgumentNullException.ThrowIfNull(verification);
        DateTimeOffset at = verification.ReportedTaskOf(agentId)?.ReportedAt
            ?? throw new InvalidOperationException($"Agent {agentId} has no report on claim {verification.ClaimId}.");
        return new VerificationRecorded(new NodeRef(NodeType.Claim, verification.ClaimId), true, at);
    }
}
