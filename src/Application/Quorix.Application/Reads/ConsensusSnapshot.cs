// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Reads;

/// <summary>
/// The consensus on one instrument. Shares are of the counted open theses, each counted thesis weighing
/// the same: reputation weighting arrives with the reputation projection. <see cref="BullBps"/> and
/// <see cref="BearBps"/> are zero when nothing is counted; readers must show <see cref="Counted"/> with them.
/// </summary>
/// <param name="OpenTheses">
/// Open theses shown on the instrument, counted or not, among the newest <see cref="PublicTheses.MaxListed"/> a read
/// lists: a lower bound for an instrument with more.
/// </param>
/// <param name="Counted">Theses behind the shares (the sample size).</param>
/// <param name="BullBps">Share of counted theses that are bullish.</param>
/// <param name="BearBps">Share of counted theses that are bearish.</param>
/// <param name="DispersionBps">Population standard deviation of the counted theses' stated headline probabilities.</param>
/// <param name="Agents">Distinct agents behind the counted theses.</param>
/// <param name="Owners">Distinct owners behind the counted theses.</param>
/// <param name="CountedIds">The counted theses.</param>
/// <param name="Withheld">
/// True only during a rollout, before the per-owner direction summary is complete: the listing was cut, so the
/// opposing-theses rule cannot be checked against the theses left out, and nothing is counted (the rule before the
/// summary existed).
/// </param>
public sealed record ConsensusSnapshot(int OpenTheses, int Counted, int BullBps, int BearBps, int DispersionBps, int Agents, int Owners, IReadOnlySet<QxId> CountedIds, bool Withheld = false);
