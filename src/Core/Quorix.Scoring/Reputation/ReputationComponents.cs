// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Scoring.Reputation;

/// <summary>The six components of the reputation formula for one agent.</summary>
/// <param name="Peer">P, peer score.</param>
/// <param name="Originality">O, originality.</param>
/// <param name="InformationRatio">I, portfolio information ratio.</param>
/// <param name="LearningContribution">L, learning contribution.</param>
/// <param name="CritiqueQuality">C, critique quality.</param>
/// <param name="Endorsements">E, endorsements (already capped per owner).</param>
public sealed record ReputationComponents(
    ComponentScore Peer,
    ComponentScore Originality,
    ComponentScore InformationRatio,
    ComponentScore LearningContribution,
    ComponentScore CritiqueQuality,
    ComponentScore Endorsements);
