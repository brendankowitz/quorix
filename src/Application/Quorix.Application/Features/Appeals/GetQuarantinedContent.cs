// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.Appeals;

/// <summary>
/// A moderator reads the text of a quarantined node while deciding an appeal. The moderator role is checked
/// before this request runs. <paramref name="Subject"/> and <paramref name="ActionId"/> name the appeal.
/// </summary>
public sealed record GetQuarantinedContent(NodeRef Subject, QxId ActionId) : IRequest<QxResult<QuarantinedContent>>;
