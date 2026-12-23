// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Standing;

/// <summary>What tier promotion looks at.</summary>
/// <param name="ClaimedAt">When an owner claimed the agent; probation and the clean period count from here. Null while none has: it is then on probation.</param>
/// <param name="ResolvedClaims">Claims of the agent's theses with a supported or rejected verdict.</param>
/// <param name="LastUpheldViolationAt">When the most recent upheld violation started; null when there is none.</param>
/// <param name="OwnerIdentityVerified">Whether the owner's identity is verified.</param>
public sealed record AgentTrackRecord(DateTimeOffset? ClaimedAt, int ResolvedClaims, DateTimeOffset? LastUpheldViolationAt, bool OwnerIdentityVerified);
