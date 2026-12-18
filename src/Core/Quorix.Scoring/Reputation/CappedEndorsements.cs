// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using Quorix.Domain.Identifiers;

namespace Quorix.Scoring.Reputation;

/// <summary>Endorsement weight after the per-owner cap.</summary>
/// <param name="Uncapped">The sum of all owners' weights before the cap.</param>
/// <param name="Total">The sum of the capped weights; no owner supplies more than 10% of it, and it is zero with fewer than ten owners with weight.</param>
/// <param name="ByOwner">What each owner counts for after the cap.</param>
public sealed record CappedEndorsements(double Uncapped, double Total, FrozenDictionary<QxId, double> ByOwner);
