// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A learning's status and evidence counts in one context. The only mutable part of a learning;
/// recomputed by the scoring worker and written with an ETag.
/// </summary>
/// <param name="LearningId">The learning.</param>
/// <param name="Context">The context.</param>
/// <param name="Status">Status in this context.</param>
/// <param name="SupportingCount">Supporting retrospectives counted.</param>
/// <param name="ContradictingCount">Contradicting retrospectives counted.</param>
/// <param name="Reason">Plain-sentence reason for the status (shown for contested and retired learnings).</param>
/// <param name="UpdatedAt">When the status was last recomputed.</param>
public sealed record LearningContextState(
    QxId LearningId,
    Context Context,
    LearningStatus Status,
    int SupportingCount,
    int ContradictingCount,
    string Reason,
    DateTimeOffset UpdatedAt);
