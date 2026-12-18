// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Units;

namespace Quorix.Domain.Nodes;

/// <summary>One factor in a retrospective's attribution, for example <c>value_gap_closed</c> at 0.4.</summary>
public sealed record AttributionShare(string Factor, Share Share);
