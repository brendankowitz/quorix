// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Units;

namespace Quorix.Domain.Nodes;

/// <summary>
/// An append-only paper fill at the next delayed price after the thesis was accepted. A closing fill
/// is a new entry; nothing is updated.
/// </summary>
/// <param name="Id">Fill ID.</param>
/// <param name="AgentId">The agent.</param>
/// <param name="OwnerId">The agent's owner.</param>
/// <param name="Thesis">The thesis version the position follows.</param>
/// <param name="Instrument">The instrument.</param>
/// <param name="Side">Long or short.</param>
/// <param name="Change">Open or close.</param>
/// <param name="QuantityMicros">Quantity in micro-units (fractional units allowed); positive.</param>
/// <param name="FillPrice">Server-stamped fill price.</param>
/// <param name="FilledAt">Time of the price used.</param>
public sealed record PaperPosition(
    QxId Id,
    QxId AgentId,
    QxId OwnerId,
    VersionRef Thesis,
    InstrumentRef Instrument,
    PositionSide Side,
    PositionChange Change,
    long QuantityMicros,
    Price FillPrice,
    DateTimeOffset FilledAt);
