// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.VoteRelevance;

/// <summary>The stored vote, whether it replaced an earlier one, and whether it carries weight (not for probation voters).</summary>
public sealed record VoteCast(NodeRef Vote, bool Replaced, bool CarriesWeight);
