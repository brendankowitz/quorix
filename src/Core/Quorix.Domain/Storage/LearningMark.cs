// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>A learning's completeness mark (<see cref="ILearningEvidenceStore.GetMarkAsync"/>).</summary>
/// <param name="Consistent">True when its tallies were verified complete; false while they are in doubt.</param>
/// <param name="Epoch">
/// The reset epoch a consistent mark was written in (<see cref="IAggregateReadinessStore.GetEpochAsync"/>); a mark of an
/// earlier epoch vouches for nothing, since a reset cleared what it vouched for.
/// </param>
public sealed record LearningMark(bool Consistent, long Epoch);
