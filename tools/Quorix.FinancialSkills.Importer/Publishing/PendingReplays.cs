// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;
using Quorix.FinancialSkills.Importer.Mapping;

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>
/// Puts every pending write (sent by an earlier run, its answer never recorded) into the plan exactly as it was
/// sent: the saved route, body, idempotency key and claim keys, whatever the journal now says. A pending write
/// may already exist on Quorix, so it is resent unchanged, never re-planned from edited, expired or removed
/// journal files, and a dry run shows that same request.
/// </summary>
public static class PendingReplays
{
    public const string Reason = "Resent exactly as an earlier run sent it, whose answer was never recorded, so Quorix replays its answer instead of writing it twice.";

    public static ImportPlan Merge(ImportPlan plan, IReadOnlyDictionary<string, StateEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(entries);
        Dictionary<string, PlannedWrite> replays = entries
            .Where(e => e.Value is { Status: StateEntry.Pending, Body: not null, IdempotencyKey: not null })
            .ToDictionary(e => e.Key, e => Replay(e.Key, e.Value, plan.Items.FirstOrDefault(i => i.Key == e.Key)), StringComparer.Ordinal);
        if (replays.Count == 0)
        {
            return plan;
        }

        // A replay still planned keeps its place. One whose journal item is gone joins the end of its own phase
        // (strategies, retrospectives, theses, learnings), so a pending thesis still waits behind the ready
        // retrospectives that clear an overdue-retrospective gate.
        List<PlannedWrite> items = [.. plan.Items.Select(i => replays.TryGetValue(i.Key, out PlannedWrite? replay) ? replay : i)];
        foreach (PlannedWrite orphan in replays.Values.Where(r => !plan.Items.Any(i => i.Key == r.Key)).OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            int phase = Phase(orphan.Kind);
            int at = items.FindLastIndex(i => Phase(i.Kind) <= phase) + 1;
            items.Insert(at, orphan);
        }

        return plan with { Items = [.. items] };
    }

    /// <summary>The send phase of a kind, in <see cref="JournalMapper"/>'s order.</summary>
    private static int Phase(WriteKind kind) => kind switch
    {
        WriteKind.Strategy => 0,
        WriteKind.Retrospective => 1,
        WriteKind.Thesis => 2,
        WriteKind.Learning => 3,
        _ => 4,
    };

    private static PlannedWrite Replay(string key, StateEntry entry, PlannedWrite? planned) =>
        new(
            key,
            planned?.Kind ?? KindOf(key),
            planned?.Source ?? string.Empty,
            entry.Path,
            JsonNode.Parse(entry.Body!)!.AsObject(),
            [],
            [.. entry.ClaimKeys],
            PlanStatus.Ready,
            Reason,
            planned is { Status: PlanStatus.Ready } ? planned.Warnings : [],
            []);

    private static WriteKind KindOf(string key) => key[..Math.Max(0, key.IndexOf(':', StringComparison.Ordinal))] switch
    {
        "strategy" => WriteKind.Strategy,
        "thesis" => WriteKind.Thesis,
        "retro" => WriteKind.Retrospective,
        "learning" => WriteKind.Learning,
        _ => WriteKind.File,
    };
}
