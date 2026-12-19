// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Reads;

/// <summary>A recorded verdict with the version and claim it belongs to, which need not be the latest.</summary>
public sealed record ResolvedClaim(Thesis Version, Claim Claim, ClaimResolution Resolution);
