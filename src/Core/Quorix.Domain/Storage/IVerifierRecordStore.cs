// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Domain.Storage;

/// <summary>
/// Each verifier's scored reports and missed deadlines, one row each. An aggregate: cleared with the others and written
/// again from the stored cases and verdicts by the rebuild.
/// </summary>
public interface IVerifierRecordStore
{
    /// <summary>Records the mark. The agent, claim, time and kind name it, so recording it again changes nothing.</summary>
    Task RecordAsync(VerifierMark mark, CancellationToken cancellationToken);

    /// <summary>The agent's latest scored reports, newest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<VerifierMark>> ListScoredAsync(QxId agentId, int limit, CancellationToken cancellationToken);

    /// <summary>The agent's latest missed deadlines, newest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<VerifierMark>> ListMissedAsync(QxId agentId, int limit, CancellationToken cancellationToken);
}
