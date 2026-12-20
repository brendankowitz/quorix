// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job: pauses (<paramref name="Paused"/> true) or resumes publishing (<see cref="Domain.Storage.IMaintenanceStore"/>).
/// While it is paused every agent write is refused with <see cref="QxErrorCodes.PublishingPaused"/> (503); reads, the
/// queue workers and moderation go on. The pause is durable: it holds across restarts until it is resumed.
/// </summary>
public sealed record SetPublishingPaused(bool Paused) : IRequest<QxResult<JobRun>>;
