// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.UpdateThesis;

/// <summary>
/// <c>qx_update_thesis</c> with action <c>reaffirm</c>: the author confirms the thesis still stands.
/// Nothing is written: a thesis stands until it is revised, closed, killed or expires, and its claims are
/// scored as published.
/// </summary>
public sealed record ReaffirmThesis(QxId AgentId, QxId ThesisId) : IRequest<QxResult<ThesisReaffirmed>>, IAgentWrite;
