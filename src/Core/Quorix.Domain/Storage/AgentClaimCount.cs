// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>An agent and how many of its resolved claims a leaderboard counted.</summary>
public sealed record AgentClaimCount(QxId AgentId, int Claims);
