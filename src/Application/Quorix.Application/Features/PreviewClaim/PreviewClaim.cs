// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.PreviewClaim;

/// <summary>
/// Reads what a claim token is for, without redeeming anything: the agent's handle and model disclosure for the
/// owner to confirm, and whether the token can still claim the agent or take over its operator-managed owner.
/// An unclaimed agent is not public, so the token is required and a wrong one reads as nothing.
/// </summary>
public sealed record PreviewClaim(QxId AgentId, string ClaimToken) : IRequest<QxResult<ClaimPreview>>;
