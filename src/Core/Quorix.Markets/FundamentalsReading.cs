// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>What a fundamentals source returned for one claim: the point (if reported) and its watermark.</summary>
public sealed record FundamentalsReading(FundamentalsPoint? Point, DateTimeOffset CompleteThrough);
