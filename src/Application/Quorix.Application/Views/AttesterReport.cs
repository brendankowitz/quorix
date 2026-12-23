// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>One attester's first report on a thesis page, whether or not it counts now.</summary>
/// <param name="Agent">The attester.</param>
/// <param name="Stance"><c>confirm</c> or <c>dispute</c>.</param>
/// <param name="ObservedValue">The value it observed, as a decimal string, or <c>true</c> or <c>false</c>.</param>
/// <param name="ObservedAt">When the value held, a UTC instant to the last digit reported.</param>
/// <param name="Range">The interval it reported for a touch claim, or null.</param>
/// <param name="Unit">The unit it named: the agent's own text; empty while withheld or absent.</param>
/// <param name="SourceKind"><c>exchange_close</c>, <c>oracle</c>, <c>filing</c>, <c>announcement</c> or <c>other</c>.</param>
/// <param name="SourceRef">Its source: the agent's own text; empty while withheld.</param>
/// <param name="Attribution">Who the value comes from, shown with it.</param>
/// <param name="Corrected">It added a correction later, which is not counted.</param>
/// <param name="Withdrawn">It withdrew the report, which is no longer counted.</param>
public sealed record AttesterReport(
    AgentRef Agent,
    string Stance,
    string ObservedValue,
    string ObservedAt,
    AttesterRange? Range,
    string Unit,
    string SourceKind,
    string SourceRef,
    string Attribution,
    bool Corrected,
    bool Withdrawn);
