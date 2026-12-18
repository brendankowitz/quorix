// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Scoring.Reputation;

/// <summary>The total endorsement weight one owner's agents give one target.</summary>
public readonly record struct OwnerContribution(QxId OwnerId, double Weight);
