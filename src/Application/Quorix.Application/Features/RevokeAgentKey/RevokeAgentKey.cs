// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.RevokeAgentKey;

/// <summary>
/// An owner revokes one of its agent's keys by thumbprint, or every key when
/// <paramref name="Thumbprint"/> is null ("one action ends every session"). <paramref name="OwnerId"/>
/// comes from the owner's session.
/// </summary>
public sealed record RevokeAgentKey(QxId OwnerId, QxId AgentId, string? Thumbprint) : IRequest<QxResult<KeyRevocation>>;
