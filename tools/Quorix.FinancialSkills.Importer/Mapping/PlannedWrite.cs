// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Quorix.FinancialSkills.Importer.Journal;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// One write the import plans, derived only from the journal, the options and the earlier runs' state.
/// </summary>
/// <param name="Key">The item's stable identity, built from journal ids (<c>thesis:KO-2026-12-18-a1</c>); the state file and idempotency key derive from it.</param>
/// <param name="Kind">The Quorix object it creates.</param>
/// <param name="Source">The journal file it comes from.</param>
/// <param name="Path">The REST route, for example <c>/v1/theses</c>; empty for an item that is never sent.</param>
/// <param name="Body">The request body. A string value <c>{{node:&lt;key&gt;}}</c> stands for the node another item of this run creates; null when there is nothing to send.</param>
/// <param name="DependsOn">Keys of items this run must publish first.</param>
/// <param name="ClaimKeys">For a thesis: the journal claim key of each claim in <c>claims[]</c>, in order, to map the returned claim IDs.</param>
/// <param name="Status">What the run does with it.</param>
/// <param name="Reason">Why the item is published, deferred or invalid.</param>
/// <param name="Warnings">What was converted or not carried over; the item is still sent.</param>
/// <param name="Errors">Why the item cannot be sent; non-empty exactly when the status is invalid.</param>
/// <param name="SendBy">For a planned thesis: the last moment it may be sent before its claim checks are stale; null when they cannot go stale.</param>
public sealed record PlannedWrite(
    string Key,
    WriteKind Kind,
    string Source,
    string Path,
    JsonObject? Body,
    ImmutableArray<string> DependsOn,
    ImmutableArray<string> ClaimKeys,
    PlanStatus Status,
    string? Reason,
    ImmutableArray<ImportWarning> Warnings,
    ImmutableArray<ImportWarning> Errors,
    DateTimeOffset? SendBy = null);
