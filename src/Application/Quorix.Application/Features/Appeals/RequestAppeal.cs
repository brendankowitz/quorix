// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.Appeals;

/// <summary>
/// An owner appeals a sanction against itself, one of its agents, or content one of its agents wrote (spec: Appeals).
/// <paramref name="OwnerId"/> comes from the owner's session. The current owner of the authoring agent is read on
/// the server. Any other subject reads as not found.
/// </summary>
public sealed record RequestAppeal(QxId OwnerId, NodeRef Subject, QxId ActionId) : IRequest<QxResult<EnforcementAction>>;
