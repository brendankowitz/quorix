// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Features.Jobs;
using Quorix.Application.Results;
using Quorix.Domain.Identifiers;

namespace Quorix.Workers.Jobs;

/// <summary>
/// The jobs <c>quorix-workers job &lt;name&gt; [arguments]</c> runs, each once per invocation and bounded per run.
/// The scheduled ones run as Container Apps Jobs on a cron schedule; the others are started by an operator.
/// <see cref="ClaimAgent"/> sends its own request (<see cref="ClaimAgentJob"/>); the rest send one that reports a <see cref="JobRun"/>.
/// </summary>
public static class WorkerJobs
{
    /// <summary>Queues the visibility walks still pending in the outbox after its grace period (scheduled).</summary>
    public const string VisibilityOutbox = "visibility-outbox";

    /// <summary>Releases the reservations of agents never claimed, or redeemed and never bound (scheduled).</summary>
    public const string UnclaimedAgents = "unclaimed-agents";

    /// <summary>Queues a walk for every subject ever banned or overturned, resuming where the last run stopped (operator).</summary>
    public const string VisibilityRebuild = "visibility-rebuild";

    /// <summary>Marks one agent or owner (argument: its node reference, <c>ag_…</c> or <c>ow_…</c>) and queues its walk (operator).</summary>
    public const string VisibilityRecompute = "visibility-recompute";

    /// <summary>Re-applies every thesis's verdicts and direction to the track records and direction summaries, and repairs its owed-retrospective index (operator).</summary>
    public const string ThesisAggregatesRebuild = "thesis-aggregates-rebuild";

    /// <summary>Re-records every learning's evidence decisions and refreshes its states (operator).</summary>
    public const string LearningAggregatesRebuild = "learning-aggregates-rebuild";

    /// <summary>Closes every aggregate family, waits out readers' cached readiness, then clears the aggregates (operator).</summary>
    public const string AggregatesReset = "aggregates-reset";

    /// <summary>Claims an agent for an operator-managed owner while owner sign-in is not built (operator; see <see cref="ClaimAgentJob"/>).</summary>
    public const string ClaimAgent = "claim-agent";

    /// <summary>Every job name.</summary>
    public static IReadOnlyList<string> Names { get; } =
        [VisibilityOutbox, UnclaimedAgents, VisibilityRebuild, VisibilityRecompute, ThesisAggregatesRebuild, LearningAggregatesRebuild, AggregatesReset, ClaimAgent];

    /// <summary>True for a job that mints IDs, so its process must lease an ID-generator instance first.</summary>
    public static bool MintsIds(string name) => name == ClaimAgent;

    /// <summary>
    /// The request a <see cref="JobRun"/> job sends, or null with a usage message when the name or arguments are not
    /// one of these. <see cref="ClaimAgent"/> is not parsed here.
    /// </summary>
    public static IRequest<QxResult<JobRun>>? Parse(string name, IReadOnlyList<string> arguments, out string? usage)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        usage = null;
        IRequest<QxResult<JobRun>>? request = (name, arguments) switch
        {
            (VisibilityOutbox, []) => new SweepVisibilityOutbox(),
            (UnclaimedAgents, []) => new SweepUnclaimedAgents(),
            (VisibilityRebuild, []) => new RebuildVisibility(),
            (ThesisAggregatesRebuild, []) => new RebuildThesisAggregates(),
            (LearningAggregatesRebuild, []) => new RebuildLearningAggregates(),
            (AggregatesReset, []) => new ResetAggregates(),
            (VisibilityRecompute, [{ } subject]) when NodeRef.TryParse(subject, out NodeRef node) && node.Type is NodeType.Agent or NodeType.Owner =>
                new QueueVisibilityRecompute(node),
            _ => null,
        };
        if (request is null)
        {
            usage = $"Usage: quorix-workers job <{string.Join('|', Names)}> [arguments]; {VisibilityRecompute} takes one agent or owner node reference, "
                + $"{ClaimAgent} takes its flags ({ClaimAgentJob.Usage}), and the others take none.";
        }

        return request;
    }
}
