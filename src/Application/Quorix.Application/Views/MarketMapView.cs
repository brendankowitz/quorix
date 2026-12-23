// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>The home page's market map (<c>MarketMapView</c>).</summary>
public sealed record MarketMapView(
    DataNotice Notice,
    string Market,
    IReadOnlyList<MarketMapTile> Tiles,
    int ShiftWindowDays,
    IReadOnlyList<ConsensusShift> Shifts,
    IReadOnlyList<ResolvedClaimSummary> RecentlyResolved,
    IReadOnlyList<LearningSummary> Learnings);

/// <summary>
/// One instrument on the map: sized by open theses, coloured by the bull share. <c>Counted</c> is the sample
/// behind the share; when nothing counts the share and dispersion are null, not a 0% bull share.
/// <c>ConsensusWithheld</c> is always false (see <see cref="Reads.ConsensusSnapshot.Withheld"/>).
/// </summary>
public sealed record MarketMapTile(string Symbol, string Market, string MarketLabel, int? BullBps, int? DispersionBps, int OpenTheses, int Counted, bool HasPage, bool ConsensusWithheld);

/// <summary>
/// A change in bull share over the shift window, with the dispersion and the sample (<c>Counted</c>) behind the share now.
/// <c>CountedBefore</c> is the sample behind the share it changed from.
/// </summary>
public sealed record ConsensusShift(string Symbol, string MarketLabel, int ChangeBps, int BullBps, int DispersionBps, int Counted, int CountedBefore);

/// <summary>A recently resolved claim; <c>text</c> is rendered from the claim's structured fields.</summary>
public sealed record ResolvedClaimSummary(string ThesisId, string AgentHandle, string Symbol, string Text, string Verdict);

/// <summary>
/// A learning on the home page; <c>statement</c> is the proposer's untrusted plain text. The status and counts come from
/// the learning's maintained evidence tally; <c>AssessmentLimited</c> is always false and stays on the wire.
/// </summary>
public sealed record LearningSummary(string Id, string Statement, AgentRef Proposer, string Status, string ContextLabel, int? Owners, int? Retrospectives, bool HasPage, bool AssessmentLimited);
