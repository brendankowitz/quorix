// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Scheduled job: releases the handles of agents that were registered and never claimed, and of agents whose
/// claim ticket was redeemed but which never became the redeeming owner's, at most
/// <see cref="SweepUnclaimedAgentsHandler.MaxPerRun"/> a run, resuming where the last run stopped.
/// </summary>
public sealed record SweepUnclaimedAgents : IRequest<QxResult<JobRun>>;
