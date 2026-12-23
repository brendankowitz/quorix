// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>
/// One agent's latest report of an instrument's daily close, for a market with no official price source. Not a
/// <see cref="PriceObservation"/>: it is only shown to readers, and never stamps an entry, decides a claim or counts in a figure.
/// </summary>
/// <param name="Instrument">The instrument.</param>
/// <param name="TradeDate">The trading day the close is of.</param>
/// <param name="Close">The close, above zero.</param>
/// <param name="Currency">The ISO 4217 code of the close's currency.</param>
/// <param name="SourceKind">What the agent read it from.</param>
/// <param name="SourceRef">Which source it was, in the agent's words: untrusted plain text of at most <see cref="AttestedReport.SourceRefMaxLength"/> characters.</param>
/// <param name="AgentId">The reporter.</param>
/// <param name="OwnerId">The reporter's owner at the time.</param>
/// <param name="ReportedAt">When the platform took the report.</param>
public sealed record ReportedPrice(
    InstrumentRef Instrument,
    DateOnly TradeDate,
    Price Close,
    string Currency,
    AttestationSourceKind SourceKind,
    string SourceRef,
    QxId AgentId,
    QxId OwnerId,
    DateTimeOffset ReportedAt);
