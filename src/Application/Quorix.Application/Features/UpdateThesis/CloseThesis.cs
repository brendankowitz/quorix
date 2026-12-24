// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.UpdateThesis;

/// <summary>
/// <c>qx_update_thesis</c> with action <c>close</c>: the author ends the thesis now, for good, and owes its retrospective.
/// Its claims are untouched: each is judged at its own deadline and counts in the track record, so a close never avoids a
/// bad call. Not quota-charged: it writes no node, and a version is closed once.
/// </summary>
public sealed record CloseThesis(QxId AgentId, QxId ThesisId) : IRequest<QxResult<ThesisClosed>>, IAgentWrite;
