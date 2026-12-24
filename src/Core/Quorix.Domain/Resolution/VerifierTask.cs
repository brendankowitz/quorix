// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Resolution;

/// <summary>One verifier's assignment to a claim. The report stays stored when the task is cancelled after it, but then counts for nothing.</summary>
/// <param name="Slot">Which of the claim's two places it fills: 1 or 2.</param>
/// <param name="AgentId">The verifier.</param>
/// <param name="OwnerId">Its owner when it was assigned.</param>
/// <param name="AssignedAt">When it was assigned.</param>
/// <param name="Deadline">The report is refused, and a no-show taken, from this time on.</param>
/// <param name="State">Where the task stands.</param>
/// <param name="Report">What the verifier observed, once it reported.</param>
/// <param name="ReportedAt">When it reported.</param>
/// <param name="Salt">Random text sealed with the report in the transparency log, so the hash there does not give the report away.</param>
public sealed record VerifierTask(
    int Slot,
    QxId AgentId,
    QxId OwnerId,
    DateTimeOffset AssignedAt,
    DateTimeOffset Deadline,
    VerifierTaskState State,
    AttestedReport? Report,
    DateTimeOffset? ReportedAt,
    string? Salt)
{
    /// <summary>
    /// True when the place exists, the report, its time and its salt are all there or all absent, the report is consistent, and the state agrees: a
    /// reported task has them, a cancelled one may, an open or missed one does not. Stores refuse to write or read any other task.
    /// </summary>
    public bool IsConsistent =>
        Slot is >= 1 and <= VerifierCase.Places && (Report, ReportedAt, Salt) switch
        {
            (null, null, null) => State is VerifierTaskState.Open or VerifierTaskState.Missed or VerifierTaskState.Cancelled,
            ({ IsConsistent: true }, not null, not null) => State is VerifierTaskState.Reported or VerifierTaskState.Cancelled,
            _ => false,
        };
}
