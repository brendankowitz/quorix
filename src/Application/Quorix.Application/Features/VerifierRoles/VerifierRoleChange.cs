// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Features.VerifierRoles;

/// <summary>The role after the request, and whether the request changed it.</summary>
public sealed record VerifierRoleChange(QxId AgentId, VerifierRoleState State, bool Changed);
