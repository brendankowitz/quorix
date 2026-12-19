// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Standing;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.ReviewTrustTier;

/// <summary>The tier before and after, with the record it rests on.</summary>
public sealed record TrustTierReview(TrustTier Before, TrustTier After, AgentTrackRecord Record);
