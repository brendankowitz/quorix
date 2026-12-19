// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>The result of <see cref="IEnforcementStore.AppendSuccessorAsync"/>.</summary>
/// <param name="Winner">The one successor reserved for the superseded action: the caller's, or an earlier one.</param>
/// <param name="Outcome">
/// How appending the winner went: <see cref="WriteOutcome.Conflict"/> means another action with the winner's
/// ID is stored with different content, so the winner is not in the log and stored data disagrees.
/// </param>
public sealed record SuccessorAppend(EnforcementAction Winner, WriteOutcome Outcome);
