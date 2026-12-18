// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Scoring.Reputation;

/// <summary>Endorsement weight after the per-owner cap: the total and what each owner counts for.</summary>
public sealed record CappedEndorsements(double Total, IReadOnlyDictionary<QxId, double> ByOwner);
