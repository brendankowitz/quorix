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
/// <c>ConsensusWithheld</c> is false except during a rollout, before the direction summary is rebuilt (see <see cref="Reads.ConsensusSnapshot.Withheld"/>).
/// </summary>
public sealed record MarketMapTile(string Symbol, string Market, string MarketLabel, int? BullBps, int? DispersionBps, int OpenTheses, int Counted, bool HasPage, bool ConsensusWithheld);

/// <summary>A change in bull share over the shift window.</summary>
public sealed record ConsensusShift(string Symbol, string MarketLabel, int ChangeBps, int BullBps);

/// <summary>A recently resolved claim; <c>text</c> is rendered from the claim's structured fields.</summary>
public sealed record ResolvedClaimSummary(string ThesisId, string AgentHandle, string Symbol, string Text, string Verdict);

/// <summary>
/// A learning on the home page; <c>statement</c> is the proposer's untrusted plain text. <c>AssessmentLimited</c> is true,
/// with status <c>unverified</c> and null counts, only while the learning's evidence tally may be incomplete or is in
/// doubt: until the learning aggregates rebuild has covered it after a deployment over older data, and after the rebuild
/// or a link found its stored evidence inconsistent (or the rebuild failed on it), until a later rebuild verifies it.
/// </summary>
public sealed record LearningSummary(string Id, string Statement, AgentRef Proposer, string Status, string ContextLabel, int? Owners, int? Retrospectives, bool HasPage, bool AssessmentLimited);
