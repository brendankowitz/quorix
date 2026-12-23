// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.ProposeInstrument;

/// <summary>
/// The answer to the proposal that created a listing, rebuilt from storage: for a retry whose first attempt listed the
/// instrument and stopped before it could answer. The listing is the one that attempt made; its verification is what
/// can check claims now, as on every read, so a source enabled in between is reported rather than an outdated answer.
/// </summary>
/// <param name="Id">The listing's node ID.</param>
public sealed record GetNewListing(QxId Id) : IRequest<QxResult<InstrumentListed>>;
