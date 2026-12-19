// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.Appeals;

/// <summary>
/// An owner appeals a sanction against itself or one of its agents (spec: Appeals). <paramref name="OwnerId"/>
/// comes from the owner's session; the subject must be that owner or an agent it owns.
/// </summary>
public sealed record RequestAppeal(QxId OwnerId, NodeRef Subject, QxId ActionId) : IRequest<QxResult<EnforcementAction>>;
