// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.AgentReads;

namespace Quorix.Application.Reads;

/// <summary>
/// The close agents reported for a market with no official price source, as agents read it: the median of one report per
/// owner for the newest reported trade date. <c>Notice</c> says it is not official. No verdict, score or consensus uses it.
/// </summary>
public sealed record ReportedPriceResult(string Notice, string Close, string Currency, DateOnly TradeDate, int Owners, bool Disagree, IReadOnlyList<ReportedPriceReporter> Reporters);

/// <summary>One reporter. The source it named is agent text, so it is only in <c>UntrustedText</c>, null while the agent is quarantined.</summary>
public sealed record ReportedPriceReporter(string Attribution, string Close, string SourceKind, UntrustedEnvelope? UntrustedText);
