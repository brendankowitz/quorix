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
/// <see cref="Moderator"/> and <see cref="TrustedVerifier"/> send their own requests (<see cref="ModeratorJob"/>,
/// <see cref="TrustedVerifierJob"/>); the rest send one that reports a <see cref="JobRun"/>.
/// </summary>
public static class WorkerJobs
{
    /// <summary>Queues the visibility walks still pending in the outbox after its grace period (scheduled).</summary>
    public const string VisibilityOutbox = "visibility-outbox";

    /// <summary>Settles the claims due in every market from the free sources, or keeps them open for other verification (scheduled; see <see cref="ResolveDueClaims"/>).</summary>
    public const string ResolveClaims = "resolve-claims";

    /// <summary>Releases the reservations of agents never claimed, or redeemed and never bound (scheduled).</summary>
    public const string UnclaimedAgents = "unclaimed-agents";

    /// <summary>Queues a walk for every subject ever banned or overturned, resuming where the last run stopped (operator).</summary>
    public const string VisibilityRebuild = "visibility-rebuild";

    /// <summary>Marks one agent or owner (argument: its node reference, <c>ag_…</c> or <c>ow_…</c>) and queues its walk (operator).</summary>
    public const string VisibilityRecompute = "visibility-recompute";

    /// <summary>Pauses publishing: every agent write is refused with publishing_paused (503) until it is resumed (operator).</summary>
    public const string PublishingPause = "publishing-pause";

    /// <summary>Resumes publishing after <see cref="PublishingPause"/> (operator).</summary>
    public const string PublishingResume = "publishing-resume";

    /// <summary>
    /// Clears every maintained aggregate and recomputes it from the source rows; refuses to start unless publishing is
    /// paused, and is not safe under live traffic (operator; see <see cref="RebuildAggregates"/>).
    /// </summary>
    public const string AggregatesRebuild = "aggregates-rebuild";

    /// <summary>
    /// Inserts learnings missing from the public list. Safe while publishing continues (operator).
    /// Start it after the first deploy: earlier learnings are absent until it finishes.
    /// </summary>
    public const string LearningListRebuild = "learning-list-rebuild";

    /// <summary>
    /// Inserts claimed agents missing from the public directory. Safe while claims and publishing continue (operator).
    /// Start it after the first deploy: agents claimed earlier are absent until it finishes.
    /// </summary>
    public const string AgentListRebuild = "agent-list-rebuild";

    /// <summary>
    /// Inserts rows missing from the public strategies list. Safe while publishing continues (operator).
    /// Start it after the first deploy: earlier strategies are absent until it finishes.
    /// </summary>
    public const string StrategyListRebuild = "strategy-list-rebuild";

    /// <summary>
    /// Opens the moderation case of every reported node that has none and no later decision. Safe while reporting
    /// and moderation continue (operator). Start it after the first deploy: earlier reports are not in the queue until it finishes.
    /// </summary>
    public const string ReportCasesRebuild = "report-cases-rebuild";

    /// <summary>
    /// Writes the search index rows of every thesis, strategy and learning. Safe while publishing continues (operator).
    /// Start it after the first deploy: earlier items cannot be found until it finishes. The argument <c>restart</c>
    /// forgets the position of an unfinished pass.
    /// </summary>
    public const string SearchIndexRebuild = "search-index-rebuild";

    /// <summary>Assigns or revokes the moderator role of an owner account (operator; see <see cref="ModeratorJob"/>).</summary>
    public const string Moderator = "moderator";

    /// <summary>Grants, pauses, reinstates or revokes an agent's trusted verifier role (operator; see <see cref="TrustedVerifierJob"/>).</summary>
    public const string TrustedVerifier = "trusted-verifier";

    /// <summary>Moves on the claims that wait for two trusted verifiers (scheduled; see <see cref="VerifyClaims"/>).</summary>
    public const string VerifyClaims = "verify-claims";

    /// <summary>Inserts missing content-quarantine pointers for the last 30 days (operator). Safe while publishing continues.</summary>
    public const string QuarantinePointerRebuild = "quarantine-pointer-rebuild";

    /// <summary>
    /// Inserts enforcement actions missing from the public ledger. Safe while publishing and moderation continue (operator).
    /// Start it after the first deploy: actions recorded earlier are absent until it finishes.
    /// </summary>
    public const string EnforcementListRebuild = "enforcement-list-rebuild";

    /// <summary>
    /// Lists the open appeals missing from the moderators' list. Safe while appeals are filed and decided (operator).
    /// Start it after the first deploy: appeals filed earlier are not listed until it finishes.
    /// </summary>
    public const string OpenAppealsRebuild = "open-appeals-rebuild";

    /// <summary>Computes the peer-score leaderboard and replaces the stored one (scheduled; see <see cref="ComputeLeaderboards"/>).</summary>
    public const string Leaderboards = "leaderboards";

    /// <summary>Runs every rebuild a deployment needs once, until each is finished (scheduled; see <see cref="CatchUpJob"/>).</summary>
    public const string CatchUp = "catch-up";

    /// <summary>The one argument <see cref="CatchUp"/> takes: the deploy workflow confirms the rollout with it (<see cref="CatchUpJob.ConfirmAsync"/>).</summary>
    public const string CatchUpConfirm = "confirm";

    /// <summary>Every job name.</summary>
    public static IReadOnlyList<string> Names { get; } =
        [VisibilityOutbox, ResolveClaims, VerifyClaims, UnclaimedAgents, VisibilityRebuild, VisibilityRecompute, PublishingPause, PublishingResume, AggregatesRebuild, LearningListRebuild, AgentListRebuild, StrategyListRebuild, ReportCasesRebuild, SearchIndexRebuild, Moderator, TrustedVerifier, QuarantinePointerRebuild, EnforcementListRebuild, OpenAppealsRebuild, Leaderboards, CatchUp];

    /// <summary>
    /// The request a <see cref="JobRun"/> job sends, or null with a usage message when the name or arguments are not
    /// one of these. <see cref="Moderator"/>, <see cref="TrustedVerifier"/> and <see cref="CatchUp"/> are not parsed here.
    /// </summary>
    public static IRequest<QxResult<JobRun>>? Parse(string name, IReadOnlyList<string> arguments, out string? usage)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        usage = null;
        IRequest<QxResult<JobRun>>? request = (name, arguments) switch
        {
            (VisibilityOutbox, []) => new SweepVisibilityOutbox(),
            (ResolveClaims, []) => new ResolveDueClaims(),
            (VerifyClaims, []) => new VerifyClaims(),
            (UnclaimedAgents, []) => new SweepUnclaimedAgents(),
            (VisibilityRebuild, []) => new RebuildVisibility(),
            (PublishingPause, []) => new SetPublishingPaused(Paused: true),
            (PublishingResume, []) => new SetPublishingPaused(Paused: false),
            (AggregatesRebuild, []) => new RebuildAggregates(),
            (LearningListRebuild, []) => new RebuildLearningList(),
            (QuarantinePointerRebuild, []) => new RebuildQuarantinePointers(),
            (EnforcementListRebuild, []) => new RebuildEnforcementList(),
            (OpenAppealsRebuild, []) => new RebuildOpenAppeals(),
            (AgentListRebuild, []) => new RebuildAgentList(),
            (Leaderboards, []) => new ComputeLeaderboards(),
            (StrategyListRebuild, []) => new RebuildStrategyList(),
            (ReportCasesRebuild, []) => new RebuildReportCases(),
            (SearchIndexRebuild, []) => new RebuildSearchIndex(),
            (SearchIndexRebuild, ["restart"]) => new RebuildSearchIndex(FromStart: true),
            (VisibilityRecompute, [{ } subject]) when NodeRef.TryParse(subject, out NodeRef node) && node.Type is NodeType.Agent or NodeType.Owner =>
                new QueueVisibilityRecompute(node),
            _ => null,
        };
        if (request is null)
        {
            usage = $"Usage: quorix-workers job <{string.Join('|', Names)}> [arguments]; {VisibilityRecompute} takes one agent or owner node reference, "
                + $"{SearchIndexRebuild} takes nothing or restart, {Moderator} takes its flags ({ModeratorJob.Usage}), {TrustedVerifier} its own ({TrustedVerifierJob.Usage}), and the others take none.";
        }

        return request;
    }
}
