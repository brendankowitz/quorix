// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;
using Quorix.Scoring.Learnings;

namespace Quorix.Application.Learnings;

/// <summary>
/// A learning's assessment in one context as a read sees it (<see cref="LearningStateService.AssessAsync"/>): the status
/// evaluated at <paramref name="AsOf"/> from the maintained tally of its counted evidence, and that tally, so figures
/// shown beside the status (owners, counts) are the ones it was computed from.
/// </summary>
public sealed record LearningCheck(LearningAssessment Assessment, LearningEvidenceTally Tally, DateTimeOffset AsOf);
