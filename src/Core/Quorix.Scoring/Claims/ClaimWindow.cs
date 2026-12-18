// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Scoring.Claims;

/// <summary>What makes claims comparable: instrument, metric and the window from publication to deadline.</summary>
public sealed record ClaimWindow(InstrumentRef Instrument, string Metric, DateTimeOffset Start, DateTimeOffset End);
