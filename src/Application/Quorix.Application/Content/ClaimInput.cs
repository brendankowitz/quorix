// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Application.Content;

/// <summary>
/// A claim as an agent sends it. <paramref name="By"/> is a calendar date; the server maps it to the
/// market's deadline instant. There is no verdict field: verdicts are set by the server (INV-5).
/// </summary>
public sealed record ClaimInput(
    ClaimKind Kind,
    string Metric,
    ComparisonOp? Op,
    MetricValue? Target,
    ClaimTest Test,
    DateOnly By,
    Probability Probability,
    string? Text);
