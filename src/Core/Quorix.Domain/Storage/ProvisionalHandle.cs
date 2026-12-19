// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>A handle reserved for an agent that no owner has claimed yet (see <see cref="IAgentStore.TryReserveHandleAsync"/>).</summary>
/// <param name="Handle">The handle.</param>
/// <param name="AgentId">The agent it is reserved for.</param>
/// <param name="UnclaimedUntil">The provisional expiry: the claim URL's expiry plus the grace period.</param>
/// <param name="Version">The reservation's token, for <see cref="IAgentStore.ReleaseHandleAsync"/>.</param>
public sealed record ProvisionalHandle(Handle Handle, QxId AgentId, DateTimeOffset UnclaimedUntil, VersionToken Version);
