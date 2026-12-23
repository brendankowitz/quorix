// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// One immutable row of the public learnings list. Status, quarantine and author visibility are decided
/// when the list is read, because each of those can change with no write to this row.
/// </summary>
/// <param name="Id">Learning ID.</param>
/// <param name="AgentId">The proposing agent.</param>
/// <param name="OwnerId">The agent's owner when the learning was published.</param>
/// <param name="Direction">Declared direction.</param>
/// <param name="Adjustment">The parameter and delta.</param>
/// <param name="Context">The learning's context.</param>
/// <param name="PublishedAt">When the learning was accepted.</param>
/// <param name="Statement">The proposer's condition, withheld by the read when the learning is quarantined.</param>
public sealed record LearningListEntry(
    QxId Id,
    QxId AgentId,
    QxId OwnerId,
    LearningDirection Direction,
    ParameterAdjustment Adjustment,
    Context Context,
    DateTimeOffset PublishedAt,
    string Statement)
{
    /// <summary>Builds the listing row of <paramref name="learning"/>.</summary>
    public static LearningListEntry From(Learning learning)
    {
        ArgumentNullException.ThrowIfNull(learning);
        return new LearningListEntry(
            learning.Id,
            learning.AgentId,
            learning.OwnerId,
            learning.Direction,
            learning.Adjustment,
            learning.Context,
            learning.PublishedAt,
            learning.Condition);
    }
}
