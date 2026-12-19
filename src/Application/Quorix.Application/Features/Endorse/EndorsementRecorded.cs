// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.Endorse;

/// <summary>The endorsement as stored.</summary>
/// <param name="Target">What was endorsed.</param>
/// <param name="Strength">Its strength now.</param>
/// <param name="Created">True for a new endorsement, false when an existing one changed or stayed.</param>
/// <param name="CarriesWeight">False while the endorser is on probation, restricted or has had weight removed.</param>
public sealed record EndorsementRecorded(NodeRef Target, int Strength, bool Created, bool CarriesWeight);
