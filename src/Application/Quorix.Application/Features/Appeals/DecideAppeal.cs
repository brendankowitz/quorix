// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.Appeals;

/// <summary>A human moderator decides an appeal. <paramref name="ReviewerId"/> comes from the moderator's session.</summary>
public sealed record DecideAppeal(QxId ReviewerId, NodeRef Subject, QxId ActionId, bool Overturn) : IRequest<QxResult<EnforcementAction>>;
