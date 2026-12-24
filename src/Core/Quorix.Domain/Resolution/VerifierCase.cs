// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Resolution;

/// <summary>
/// A claim's verification by two trusted verifiers (Amendment A1, section 5.3), stored and changed as one row. The
/// methods return the next state and leave this one alone; each keeps the history of tasks and never drops a report.
/// </summary>
/// <param name="ClaimId">The claim.</param>
/// <param name="Thesis">The thesis version that asserts it.</param>
/// <param name="RequestedAt">When verification was asked for.</param>
/// <param name="State">Where the case stands.</param>
/// <param name="NextAssignAt">When verifiers may next be drawn; moved a day on when too few were eligible.</param>
/// <param name="Tasks">Every task, oldest first; never default.</param>
/// <param name="SettledAt">When the case left <see cref="VerifierCaseState.Open"/>.</param>
/// <param name="Verdict">The verdict both verifiers reached; set when <see cref="VerifierCaseState.Agreed"/>, and kept after.</param>
/// <param name="Observed">The value recorded with it, for a numeric metric.</param>
/// <param name="ObservedAt">When that value held.</param>
public sealed record VerifierCase(
    QxId ClaimId,
    VersionRef Thesis,
    DateTimeOffset RequestedAt,
    VerifierCaseState State,
    DateTimeOffset NextAssignAt,
    ImmutableArray<VerifierTask> Tasks,
    DateTimeOffset? SettledAt = null,
    Verdict? Verdict = null,
    MetricValue? Observed = null,
    DateTimeOffset? ObservedAt = null)
{
    /// <summary>Verifiers for one claim.</summary>
    public const int Places = 2;

    /// <summary>Missed deadlines in one place that end the verification: the first gets a replacement.</summary>
    public const int MaxMissesPerPlace = 2;

    /// <summary>Tasks one claim can take, so a run of cancellations cannot grow the row without bound.</summary>
    public const int MaxTasks = 16;

    /// <summary>A new, empty case.</summary>
    public static VerifierCase Request(QxId claimId, VersionRef thesis, DateTimeOffset now) =>
        new(claimId, thesis, now, VerifierCaseState.Open, now, []);

    /// <summary>
    /// True when the state is one the platform has, an agreed case has its final verdict, and every task is consistent
    /// (<see cref="VerifierTask.IsConsistent"/>). Stores refuse to write or read any other case.
    /// </summary>
    public bool IsConsistent =>
        Enum.IsDefined(State)
        && (Verdict is null ? State != VerifierCaseState.Agreed : Verdict != Nodes.Verdict.Pending && Enum.IsDefined(Verdict.Value))
        && Tasks.All(t => t.IsConsistent);

    /// <summary>The tasks still waiting for a report.</summary>
    public IEnumerable<VerifierTask> OpenTasks => Tasks.Where(t => t.State == VerifierTaskState.Open);

    /// <summary>The reports that count: those of tasks not cancelled since, one per place.</summary>
    public ImmutableArray<VerifierTask> Reports => [.. Tasks.Where(t => t.State == VerifierTaskState.Reported).OrderBy(t => t.Slot)];

    /// <summary>The places with neither an open task nor a report.</summary>
    public ImmutableArray<int> EmptyPlaces =>
        [.. Enumerable.Range(1, Places).Where(slot => !Tasks.Any(t => t.Slot == slot && t.State is VerifierTaskState.Open or VerifierTaskState.Reported))];

    /// <summary>True when a place has used its replacement, or the case has no room for another task.</summary>
    public bool IsExhausted =>
        EmptyPlaces.Any(slot => Tasks.Count(t => t.Slot == slot && t.State == VerifierTaskState.Missed) >= MaxMissesPerPlace)
        || Tasks.Length + EmptyPlaces.Length > MaxTasks;

    /// <summary>The agent's task that waits for a report and whose deadline has not passed; null when it has none.</summary>
    public VerifierTask? OpenTaskOf(QxId agentId, DateTimeOffset now) => OpenTasks.FirstOrDefault(t => t.AgentId == agentId && now < t.Deadline);

    /// <summary>
    /// The agent's task that has its report, whatever became of the task since; null when it has none. An agent is drawn
    /// once for a claim, so there is at most one.
    /// </summary>
    public VerifierTask? ReportedTaskOf(QxId agentId) => Tasks.FirstOrDefault(t => t.AgentId == agentId && t.Report is not null);

    /// <summary>Marks every open task whose deadline has passed as missed.</summary>
    public VerifierCase Expire(DateTimeOffset now) =>
        this with { Tasks = [.. Tasks.Select(t => t.State == VerifierTaskState.Open && now >= t.Deadline ? t with { State = VerifierTaskState.Missed } : t)] };

    /// <summary>Takes back the open and reported tasks of the agents <paramref name="lost"/> names.</summary>
    public VerifierCase Cancel(Func<QxId, bool> lost)
    {
        ArgumentNullException.ThrowIfNull(lost);
        return this with
        {
            Tasks = [.. Tasks.Select(t => t.State is VerifierTaskState.Open or VerifierTaskState.Reported && lost(t.AgentId) ? t with { State = VerifierTaskState.Cancelled } : t)],
        };
    }

    /// <summary>Takes back the tasks still open, without a missed deadline; reports stay.</summary>
    public VerifierCase CancelOpen() => this with
    {
        Tasks = [.. Tasks.Select(t => t.State == VerifierTaskState.Open ? t with { State = VerifierTaskState.Cancelled } : t)],
    };

    /// <summary>Stores the report on an open task: <paramref name="reported"/> is <paramref name="task"/> with it.</summary>
    public VerifierCase Report(VerifierTask task, VerifierTask reported) => this with { Tasks = Tasks.Replace(task, reported) };

    /// <summary>Leaves the open state (or, for an official result, any other) and takes back the tasks still open.</summary>
    public VerifierCase Settle(VerifierCaseState state, DateTimeOffset now) => CancelOpen() with { State = state, SettledAt = now };
}
