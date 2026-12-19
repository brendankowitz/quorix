// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>
/// A family of maintained aggregates that becomes authoritative together, once a full rebuild pass over it completes
/// (<see cref="IAggregateReadinessStore"/>). Until then every reader and write-path check of the family keeps its
/// legacy path, while writes maintain the family's rows as usual.
/// </summary>
public enum AggregateFamily
{
    /// <summary>Per-agent and per-instrument track-record tallies (<see cref="ITrackRecordStore"/>).</summary>
    TrackRecords = 1,

    /// <summary>The per-owner direction summary (<see cref="IDirectionStore"/>).</summary>
    Directions = 2,

    /// <summary>
    /// The owed-retrospective and review indexes and the retrospective log (<see cref="IThesisStore.ListAwaitingRetrospectiveAsync"/>,
    /// <see cref="IThesisStore.ListReviewedSinceAsync"/>, <see cref="IThesisStore.ListRetrospectiveLogAsync"/>).
    /// </summary>
    RetrospectiveIndexes = 3,

    /// <summary>Learning evidence decisions and tallies (<see cref="ILearningEvidenceStore"/>).</summary>
    LearningEvidence = 4,
}
