// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.ReviewTrustTier;

/// <summary>
/// Sent by the resolve-claims job after each verdict it records: recomputes an agent's earned tier (Probation, Active, Trusted) from its
/// track record and stores it when it changed. Sanction tiers are never changed here.
/// </summary>
public sealed record ReviewTrustTier(QxId AgentId) : IRequest<QxResult<TrustTierReview>>;
