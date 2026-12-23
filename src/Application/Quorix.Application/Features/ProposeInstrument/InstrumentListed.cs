// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.ProposeInstrument;

/// <summary>The listing after a proposal.</summary>
/// <param name="Instrument">The instrument, as now listed (another agent's listing when it was there first).</param>
/// <param name="Node">Its node ID, for reports; null for a catalog instrument.</param>
/// <param name="Created">True when this proposal listed it; false when it was listed already and nothing changed.</param>
/// <param name="Verification">What can verify claims on it.</param>
public sealed record InstrumentListed(Instrument Instrument, NodeRef? Node, bool Created, Markets.MarketVerification Verification);
