// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Reads;

/// <summary>A claim with the thesis version that asserts it and that thesis's author, who may be shown.</summary>
public sealed record LocatedClaim(Thesis Thesis, Claim Claim, PublicAuthor Author);
