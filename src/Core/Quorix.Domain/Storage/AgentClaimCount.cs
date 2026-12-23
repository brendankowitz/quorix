// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>An agent and what its compared claims count towards a leaderboard's minimum, in whole claims rounded down: a trivial claim counts a tenth.</summary>
public sealed record AgentClaimCount(QxId AgentId, int Claims);
