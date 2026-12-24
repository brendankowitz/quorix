// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Application.Appeals;
using Quorix.Application.Configuration;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Enforcement;

/// <summary>
/// Applies the sanctions ladder. Every action is appended to the enforcement log with its reason code,
/// evidence, rules version and decider, then its side effects run (bans revoke keys and mark agents
/// banned). Standing is computed from the log, so a failed side effect never weakens a sanction.
/// </summary>
/// <remarks>
/// A ban or its overturn also owes a visibility walk (the instrument listing and the learning states its
/// subject's content feeds; see <c>RecomputeVisibility</c>). Before the action is recorded, the subject is marked in
/// <see cref="IVisibilityOutbox"/> under that action's ID, so obligations of different actions never settle each
/// other; after the effects, the walk is queued. A crash in between leaves the obligation for the outbox sweep,
/// which first finishes the action's recorded effects (<see cref="FinishRecordedEffectsAsync"/>) and only then
/// queues the walk; an obligation whose action never landed is dropped once it is old enough.
/// <para>An original action is listed for the public ledger before it is recorded, so a recorded action is always
/// listed, unless the listing's key is damaged. A stop in between leaves a row that shows nothing, because its action
/// does not exist.</para>
/// </remarks>
public sealed class EnforcementService(
    IEnforcementStore enforcement,
    IAgentStore agents,
    IOwnerStore owners,
    IThesisStore theses,
    IStrategyStore strategies,
    ContentAuthors authors,
    OpenAppeals openAppeals,
    EnforcementLister lister,
    IQxIdGenerator ids,
    RulesOptions rules,
    IVisibilityOutbox visibility,
    IVisibilityQueue visibilityQueue,
    TimeProvider timeProvider)
{
    /// <summary>Conditional-update attempts before giving up on a side effect.</summary>
    public const int MaxUpdateAttempts = 5;

    /// <summary>How long recording an appeal may take once it has begun, whatever its caller does.</summary>
    public static readonly TimeSpan AppealCompletionLimit = TimeSpan.FromSeconds(10);

    /// <summary>Applies a sanction after checking it against <see cref="SanctionPolicy"/>.</summary>
    public Task<QxResult<EnforcementAction>> ApplyAsync(SanctionDecision decision, CancellationToken cancellationToken) =>
        ApplyAsync(decision, null, cancellationToken);

    /// <summary>
    /// Applies a sanction. With <paramref name="fixedAs"/> (its ID, decision time and rules version fixed
    /// before the first attempt) a retried or replayed application rebuilds the identical action and is a
    /// no-op rather than a second sanction, even after the clock moved or the rules version changed.
    /// Without it a new ID, the current time and the current rules version are used.
    /// </summary>
    /// <remarks>
    /// The prior-tier snapshot of a ban is taken from the agents before they are banned, so a retry cannot
    /// rebuild it once the first attempt banned some of them. A retry with a fixed ID therefore reads the
    /// recorded action first: if it describes the same decision it is reused, snapshot included, and the
    /// remaining effects (tiers, key revocation) run again for the agents in the snapshot, which is
    /// idempotent. They are skipped when the action is no longer in force (an appeal overturned it), so a
    /// late retry never re-bans.
    /// </remarks>
    /// <returns>
    /// A <see cref="QxErrorCodes.DataIntegrity"/> failure when an action with the fixed ID is already recorded
    /// for a different decision: fixed IDs are minted by the server before the first attempt, so the
    /// sanction stored is not the one this call describes.
    /// </returns>
    public async Task<QxResult<EnforcementAction>> ApplyAsync(SanctionDecision decision, FixedSanction? fixedAs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        IReadOnlyList<Domain.Content.ValidationError> errors = SanctionPolicy.Validate(decision);
        if (errors.Count > 0)
        {
            return QxResult.Failure<EnforcementAction>(QxError.Invalid(errors));
        }

        if (fixedAs is not null)
        {
            IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, decision.Subject, cancellationToken);
            if (history.FirstOrDefault(a => a.Id == fixedAs.ActionId) is { } recorded)
            {
                return await ResumeAsync(recorded, history, decision, fixedAs, cancellationToken);
            }
        }

        DateTimeOffset now = fixedAs?.DecidedAt ?? timeProvider.GetUtcNow();
        // A tier review between this read and the ban's own write is not seen. After an overturn the agent then has the
        // tier from before that review until its next one.
        TrustTier? priorTier = decision.Step == SanctionStep.AgentBan
            ? (await agents.GetAsync(decision.Subject.Id, cancellationToken))?.Value.Tier
            : null;
        if (priorTier == TrustTier.Banned)
        {
            // Another ban got there first, or was overturned and its tier not given back yet: its snapshot holds the tier.
            // The one in force comes first: with clocks apart, an older ban can have the later ID.
            // With none in force that cannot be told: a tier not given back, clocks apart and two bans give the older tier.
            IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, decision.Subject, cancellationToken);
            priorTier = StandingPolicy.InForceOfRecord(history, now).Concat(history).FirstOrDefault(a => a.Step == SanctionStep.AgentBan && a.PriorTier is not null)?.PriorTier;
        }

        List<QxId> ownerAgents = [];
        ImmutableArray<AgentPriorTier>.Builder priorAgentTiers = ImmutableArray.CreateBuilder<AgentPriorTier>();
        if (decision.Step == SanctionStep.OwnerBan)
        {
            await foreach (QxId agentId in OwnerAgentsAsync(decision.Subject.Id, cancellationToken))
            {
                ownerAgents.Add(agentId);
                if ((await agents.GetAsync(agentId, cancellationToken))?.Value.Tier is { } tier and not TrustTier.Banned)
                {
                    priorAgentTiers.Add(new AgentPriorTier(agentId, tier));
                }
            }
        }

        EnforcementAction action = new(
            fixedAs?.ActionId ?? ids.NewId(),
            decision.Subject,
            decision.Step,
            decision.ReasonCode,
            decision.Evidence,
            decision.DecidedBy,
            [.. decision.ReviewerIds.Distinct()],
            now,
            decision.Duration is { } duration ? now + duration : null,
            AppealState.None,
            null)
        {
            RulesVersion = fixedAs?.RulesVersion ?? rules.CurrentVersion,
            SubjectVersion = fixedAs is null ? await LatestVersionAsync(decision, cancellationToken) : fixedAs.SubjectVersion,
            SubjectHash = fixedAs?.SubjectHash,
            PriorTier = priorTier,
            PriorAgentTiers = priorAgentTiers.ToImmutable(),
        };

        await lister.ListForSanctionAsync(action, fixedAs?.AuthorId, cancellationToken);
        VisibilityMark? mark = await MarkVisibilityAsync(action.Step, action.Subject, action.Id, cancellationToken);
        if (await enforcement.AppendAsync(action, cancellationToken) == WriteOutcome.Conflict)
        {
            return QxResult.Failure<EnforcementAction>(QxError.DataIntegrity(
                $"Enforcement action {action.Id} is already recorded with different content; operators must investigate."));
        }

        if (decision.Step == SanctionStep.AgentBan)
        {
            await BanAgentAsync(decision.Subject.Id, cancellationToken);
        }
        else if (decision.Step == SanctionStep.OwnerBan)
        {
            foreach (QxId agentId in ownerAgents)
            {
                await BanAgentAsync(agentId, cancellationToken);
            }
        }

        await QueueVisibilityAsync(mark, cancellationToken);
        return QxResult.Success(action);
    }

    // A content quarantine applied after the node exists holds the latest stored version. Publication
    // fixes the version on the accepted message instead, because the home row may not exist yet.
    private async Task<int?> LatestVersionAsync(SanctionDecision decision, CancellationToken cancellationToken)
    {
        if (decision.Step != SanctionStep.ContentQuarantine)
        {
            return null;
        }

        return decision.Subject.Type switch
        {
            NodeType.Thesis => (await theses.GetAsync(decision.Subject.Id, null, cancellationToken))?.Version,
            NodeType.Strategy => (await strategies.GetAsync(decision.Subject.Id, null, cancellationToken))?.Version,
            _ => null,
        };
    }

    private async Task<QxResult<EnforcementAction>> ResumeAsync(
        EnforcementAction recorded,
        IReadOnlyList<EnforcementAction> history,
        SanctionDecision decision,
        FixedSanction fixedAs,
        CancellationToken cancellationToken)
    {
        bool same = recorded.Subject == decision.Subject
            && recorded.Step == decision.Step
            && string.Equals(recorded.ReasonCode, decision.ReasonCode, StringComparison.Ordinal)
            && string.Equals(recorded.RulesVersion, fixedAs.RulesVersion, StringComparison.Ordinal)
            && recorded.StartsAt == fixedAs.DecidedAt
            && Agree(recorded.SubjectVersion, fixedAs.SubjectVersion)
            && Agree(recorded.SubjectHash, fixedAs.SubjectHash)
            && recorded.EndsAt == (decision.Duration is { } duration ? fixedAs.DecidedAt + duration : null)
            && recorded.DecidedBy == decision.DecidedBy
            && recorded.Evidence.SequenceEqual(decision.Evidence)
            && recorded.ReviewerIds.SequenceEqual(decision.ReviewerIds.Distinct());
        if (!same)
        {
            return QxResult.Failure<EnforcementAction>(QxError.DataIntegrity(
                $"Enforcement action {recorded.Id} is already recorded for a different decision; operators must investigate."));
        }

        // A version of the service without the ledger may have recorded it.
        await lister.ListForSanctionAsync(recorded, fixedAs.AuthorId, cancellationToken);
        EnforcementAction current = ContentQuarantineLinks.Current(history, recorded.Id) ?? recorded;
        if (!StandingPolicy.InForceOfRecord(history, timeProvider.GetUtcNow()).Any(a => a.Id == current.Id))
        {
            return QxResult.Success(recorded);
        }

        VisibilityMark? mark = await MarkVisibilityAsync(recorded.Step, recorded.Subject, recorded.Id, cancellationToken);
        await BanEffectsAsync(recorded, cancellationToken);
        await QueueVisibilityAsync(mark, cancellationToken);
        return QxResult.Success(recorded);

        // During a rolling deploy a worker that does not know the held version and hash can drop them from a
        // message it queues again, or record the action without them. What one side does not say is no conflict.
        static bool Agree<T>(T? stored, T? sent)
            where T : struct => stored is null || sent is null || stored.Value.Equals(sent.Value);
    }

    /// <summary>
    /// Applies a sanction unless the same step, reason and evidence was already recorded against the same
    /// subject on the current UTC day, and returns the earlier action in that case. Used for automated
    /// notices that a misbehaving agent could otherwise repeat without limit. Two hits racing within the
    /// same moment can both record; a duplicate notice is harmless.
    /// </summary>
    public async Task<QxResult<EnforcementAction>> ApplyOncePerDayAsync(SanctionDecision decision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset dayStart = new(now.UtcDateTime.Date, TimeSpan.Zero);
        string? token = null;
        do
        {
            Page<EnforcementAction> page = await enforcement.ListAsync(decision.Subject, 100, token, cancellationToken);
            foreach (EnforcementAction action in page.Items)
            {
                if (action.StartsAt < dayStart)
                {
                    // Newest first: nothing older can be from today.
                    return await ApplyAsync(decision, cancellationToken);
                }

                if (action.Step == decision.Step
                    && string.Equals(action.ReasonCode, decision.ReasonCode, StringComparison.Ordinal)
                    && action.Evidence.SequenceEqual(decision.Evidence))
                {
                    return QxResult.Success(action);
                }
            }

            token = page.ContinuationToken;
        }
        while (token is not null);

        return await ApplyAsync(decision, cancellationToken);
    }

    /// <summary>
    /// A confirmed attempt to extract credentials or move funds skips the ladder to step 5: the agent and
    /// every agent of its owner are suspended for the automated maximum of 72 hours, pending human review.
    /// </summary>
    public async Task<QxResult<ImmutableArray<EnforcementAction>>> ApplySeriousBreachAsync(
        QxId agentId,
        string reasonCode,
        ImmutableArray<NodeRef> evidence,
        CancellationToken cancellationToken)
    {
        Versioned<Agent>? agent = await agents.GetAsync(agentId, cancellationToken);
        if (agent is null)
        {
            return QxResult.Failure<ImmutableArray<EnforcementAction>>(QxError.NotFound("No agent has that ID."));
        }

        List<NodeRef> subjects = [new(NodeType.Agent, agentId)];
        if (agent.Value.OwnerId is { } ownerId)
        {
            subjects.Add(new NodeRef(NodeType.Owner, ownerId));
        }

        ImmutableArray<EnforcementAction>.Builder applied = ImmutableArray.CreateBuilder<EnforcementAction>();
        foreach (NodeRef subject in subjects)
        {
            QxResult<EnforcementAction> result = await ApplyAsync(
                new SanctionDecision(subject, SanctionStep.Suspension, reasonCode, evidence, DecisionMaker.Automated, [], SanctionPolicy.MaxAutomatedSuspension),
                cancellationToken);
            if (!result.IsSuccess)
            {
                return QxResult.Failure<ImmutableArray<EnforcementAction>>(result.Error!);
            }

            applied.Add(result.Value);
        }

        return QxResult.Success(applied.ToImmutable());
    }

    /// <summary>The owner appeals an action from step 2 up, within 30 days. Recorded as a new action that supersedes it.</summary>
    public async Task<QxResult<EnforcementAction>> RequestAppealAsync(NodeRef subject, QxId actionId, CancellationToken cancellationToken)
    {
        // Read once: a change after this read is caught when the successor is reserved, not by a second read.
        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, subject, cancellationToken);
        if (ContentQuarantineLinks.Original(history, actionId) is not { } original
            || ContentQuarantineLinks.Current(history, actionId) is not { } current)
        {
            return QxResult.Failure<EnforcementAction>(QxError.NotFound("No sanction with that ID is recorded against that subject."));
        }

        if (current.Step == SanctionStep.ContentQuarantine && ContentQuarantineLinks.WasWithdrawn(original, current))
        {
            return QxResult.Failure<EnforcementAction>(QxError.Conflict("This quarantine was withdrawn because its write did not land. It cannot be appealed."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (current.Step == SanctionStep.Notice)
        {
            return QxResult.Failure<EnforcementAction>(QxError.Conflict("Notices cannot be appealed; they carry no penalty."));
        }

        if (current.Appeal != AppealState.None)
        {
            if (current.Appeal == AppealState.Requested)
            {
                // The request that recorded it can have stopped before it was listed (below).
                await openAppeals.AddAsync(subject, current.Id, cancellationToken);
            }

            return QxResult.Failure<EnforcementAction>(QxError.Conflict("This sanction has already been appealed."));
        }

        if (now - current.StartsAt > SanctionPolicy.AppealWindow)
        {
            return QxResult.Failure<EnforcementAction>(QxError.Conflict("The 30-day appeal window for this sanction has closed."));
        }

        // Once begun it is finished whether or not the caller waits: each abandoned attempt would leave an entry in the
        // moderators' list that points at nothing. A storage that hangs must not hold the request either.
        using CancellationTokenSource finishing = new(AppealCompletionLimit, timeProvider);
        try
        {
            return await RecordAppealAsync(current, finishing.Token);
        }
        catch (OperationCanceledException exception) when (finishing.IsCancellationRequested)
        {
            throw new TimeoutException($"The appeal was not recorded within {AppealCompletionLimit}; send it again.", exception);
        }
    }

    // A concurrent request for the same appeal wins the same way; anything else that superseded the sanction first (a
    // decision, a withdrawal) means it changed under us.
    private async Task<QxResult<EnforcementAction>> RecordAppealAsync(EnforcementAction current, CancellationToken cancellationToken)
    {
        // Listed for the moderators first, under the ID the appeal is then recorded with, so no appeal is recorded unlisted.
        QxId appealId = ids.NewId();
        VersionToken listed = await openAppeals.AddAsync(current.Subject, appealId, cancellationToken);
        QxResult<EnforcementAction> superseded = await SupersedeAsync(current, current with { Id = appealId, Appeal = AppealState.Requested }, cancellationToken);
        if (!superseded.IsSuccess)
        {
            return superseded;
        }

        EnforcementAction recorded = superseded.Value;
        if (recorded.Id != appealId)
        {
            if (recorded.Appeal == AppealState.Requested)
            {
                // An earlier request reserved the appeal, and this one recorded it if that one had stopped before.
                await openAppeals.AddAsync(current.Subject, recorded.Id, cancellationToken);
            }

            await openAppeals.RemoveUnusedAsync(appealId, listed, cancellationToken);
        }

        return recorded.Appeal == AppealState.Requested
            ? QxResult.Success(recorded)
            : QxResult.Failure<EnforcementAction>(QxError.Conflict("This sanction changed while the appeal was being filed; read it again."));
    }

    /// <summary>
    /// A human reviewer who was not involved decides an appeal. Overturned actions stop being in force;
    /// the outcome is recorded as a new action that supersedes the appealed one.
    /// </summary>
    /// <remarks>
    /// The decision is recorded before an overturned ban gives agents their tiers back, so a failure in
    /// between (cancellation, a storage fault, a crash) leaves the decision in force with some or all
    /// stored tiers still Banned. The same reviewer sending the same decision again completes it: the
    /// recorded outcome is returned and the tiers are restored again, which is idempotent (only agents
    /// still stored as Banned and under no other ban are changed).
    /// </remarks>
    public async Task<QxResult<EnforcementAction>> DecideAppealAsync(NodeRef subject, QxId actionId, QxId reviewerId, bool overturn, CancellationToken cancellationToken) =>
        await DecideAppealAsync(subject, await EnforcementHistory.ReadAllAsync(enforcement, subject, cancellationToken), actionId, reviewerId, overturn, cancellationToken);

    /// <summary>
    /// <see cref="DecideAppealAsync(NodeRef, QxId, QxId, bool, CancellationToken)"/> for a caller that has just read the subject's whole
    /// <paramref name="history"/>. One that has changed since is refused where the decision is recorded.
    /// </summary>
    public async Task<QxResult<EnforcementAction>> DecideAppealAsync(NodeRef subject, IReadOnlyList<EnforcementAction> history, QxId actionId, QxId reviewerId, bool overturn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (ContentQuarantineLinks.Original(history, actionId) is not { } original
            || ContentQuarantineLinks.Current(history, actionId) is not { } current)
        {
            return QxResult.Failure<EnforcementAction>(QxError.NotFound("No sanction with that ID is recorded against that subject."));
        }

        if (current.Step == SanctionStep.ContentQuarantine && ContentQuarantineLinks.WasWithdrawn(original, current))
        {
            return QxResult.Failure<EnforcementAction>(QxError.Conflict("This quarantine was withdrawn because its write did not land. It cannot be decided."));
        }

        // The quarantine is recorded before the home write. Until that write lands, or after it loses, the stored
        // text is not the quarantined write, so a decision must not be recorded against it.
        if (current.Step == SanctionStep.ContentQuarantine)
        {
            (int? version, ContentHash? hash) = ContentQuarantineLinks.HeldWrite(original, current);
            if (!await authors.IsStoredAsync(subject, version, hash, cancellationToken))
            {
                return QxResult.Failure<EnforcementAction>(ContentAuthors.NotStored());
            }
        }

        if (current.Appeal is AppealState.Overturned or AppealState.Upheld)
        {
            if (!IsDecision(current, reviewerId, overturn))
            {
                return QxResult.Failure<EnforcementAction>(QxError.Conflict("This appeal has already been decided."));
            }

            await CompleteDecisionAsync(current, cancellationToken);
            return QxResult.Success(current);
        }

        if (current.Appeal != AppealState.Requested)
        {
            return QxResult.Failure<EnforcementAction>(QxError.Conflict("There is no open appeal on this sanction."));
        }

        if (current.ReviewerIds.Contains(reviewerId))
        {
            return QxResult.Failure<EnforcementAction>(QxError.Forbidden("An appeal must be decided by a reviewer who was not involved in the original decision."));
        }

        // Marked under the decision's own ID before it is recorded: a crash right after it leaves the overturn's walk
        // owed, and a decision that loses to another reviewer leaves an obligation the sweep drops.
        QxId decisionId = ids.NewId();
        if (overturn)
        {
            await MarkVisibilityAsync(current.Step, current.Subject, decisionId, cancellationToken);
        }

        EnforcementAction outcome = current with
        {
            Appeal = overturn ? AppealState.Overturned : AppealState.Upheld,
            DecidedBy = DecisionMaker.Human,
            ReviewerIds = [.. current.ReviewerIds, reviewerId],
        };
        // One successor per action: of two reviewers deciding at once, the first reserved wins. The other
        // is refused, unless it is the same reviewer sending the same decision again (a retry).
        QxResult<EnforcementAction> superseded = await SupersedeAsync(current, outcome with { Id = decisionId }, cancellationToken);
        if (!superseded.IsSuccess)
        {
            return superseded;
        }

        EnforcementAction recorded = superseded.Value;
        if (!IsDecision(recorded, reviewerId, overturn))
        {
            return QxResult.Failure<EnforcementAction>(QxError.Conflict("This appeal has already been decided."));
        }

        await CompleteDecisionAsync(recorded, cancellationToken);
        return QxResult.Success(recorded);
    }

    private static bool IsDecision(EnforcementAction action, QxId reviewerId, bool overturn) =>
        action.Appeal is AppealState.Overturned or AppealState.Upheld
        && action.DecidedBy == DecisionMaker.Human
        && action.ReviewerIds.Length > 0
        && action.ReviewerIds[^1] == reviewerId
        && (action.Appeal == AppealState.Overturned) == overturn;

    /// <summary>
    /// Ends an automated content quarantine because the write it was applied with did not land (it lost a
    /// version race or never reached storage), by appending a link that supersedes it with an earlier end.
    /// It is recorded even when the quarantine has already run out: otherwise the owner could appeal an
    /// action whose write no moderator can ever read. Idempotent: an unknown, withdrawn or overturned
    /// action is left alone. If another link superseded the action first (an appeal request), the
    /// withdrawal is applied to that link instead.
    /// </summary>
    public async Task WithdrawAsync(NodeRef subject, QxId actionId, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxUpdateAttempts; attempt++)
        {
            IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, subject, cancellationToken);
            if (ContentQuarantineLinks.Original(history, actionId) is not { } original
                || ContentQuarantineLinks.Current(history, actionId) is not { } current
                || IsSettled(original, current))
            {
                return;
            }

            DateTimeOffset end = ContentQuarantineLinks.WithdrawnEnd(original, timeProvider.GetUtcNow());
            QxResult<EnforcementAction> superseded = await SupersedeAsync(current, current with { EndsAt = end, DecidedBy = DecisionMaker.Automated }, cancellationToken);
            EnforcementAction recorded = superseded.IsSuccess ? superseded.Value : throw new InvalidOperationException(superseded.Error!.Message);
            if (IsSettled(original, recorded))
            {
                return;
            }
        }

        throw new InvalidOperationException($"Could not withdraw enforcement action {actionId} after {MaxUpdateAttempts} attempts; it kept being superseded.");

        static bool IsSettled(EnforcementAction original, EnforcementAction link) =>
            link.Appeal == AppealState.Overturned || ContentQuarantineLinks.WasWithdrawn(original, link);
    }

    // An overturned ban gives each agent back the tier recorded on the ban (Probation when none was).
    // An agent still under a ban in force (its own agent ban, or its owner's ban; a ban applied after the
    // overturn counts too, so a late retry never lifts it) stays banned. Keys stay revoked: the owner
    // registers a new key, because the old one may be what was abused.
    private async Task CompleteDecisionAsync(EnforcementAction decided, CancellationToken cancellationToken)
    {
        if (decided.Appeal == AppealState.Overturned)
        {
            VisibilityMark? mark = await MarkVisibilityAsync(decided.Step, decided.Subject, decided.Id, cancellationToken);
            await RestoreTiersAsync(decided, cancellationToken);
            await QueueVisibilityAsync(mark, cancellationToken);
        }

        // A decision supersedes the appeal it decides.
        await openAppeals.SettleAsync(decided.Subject, decided.Supersedes!.Value, cancellationToken);
    }

    /// <summary>
    /// Finishes the recorded effects of <paramref name="cause"/>'s action, as they stand now: the tiers an overturn
    /// restores when the chain's latest link is an overturn, or the bans when it is a ban still in force. Idempotent.
    /// The visibility walk and the outbox sweep run it before walking, so a walk never reads a standing that an
    /// interrupted overturn left half done.
    /// </summary>
    /// <returns>False when the action is not recorded (it may never land).</returns>
    public async Task<bool> FinishRecordedEffectsAsync(VisibilityCause cause, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cause);
        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, cause.Subject, cancellationToken);
        if (ContentQuarantineLinks.Current(history, cause.ActionId) is not { } link)
        {
            return false;
        }

        if (link.Appeal == AppealState.Overturned)
        {
            await RestoreTiersAsync(link, cancellationToken);
        }
        else if (StandingPolicy.InForceOfRecord(history, timeProvider.GetUtcNow()).Any(a => a.Id == link.Id))
        {
            await BanEffectsAsync(link, cancellationToken);
        }

        return true;
    }

    private async Task RestoreTiersAsync(EnforcementAction decided, CancellationToken cancellationToken)
    {
        if (decided.Step == SanctionStep.AgentBan)
        {
            await RestoreTierAsync(decided.Subject.Id, decided.PriorTier ?? TrustTier.Probation, cancellationToken);
        }
        else if (decided.Step == SanctionStep.OwnerBan)
        {
            foreach (AgentPriorTier prior in decided.PriorAgentTiers)
            {
                await RestoreTierAsync(prior.AgentId, prior.Tier, cancellationToken);
            }
        }
    }

    // Only agents in the recorded snapshot: an overturn restores exactly those. An agent whose claim bound it to the
    // owner after the snapshot keeps its stored tier and keys; it is banned anyway, because standing counts the
    // owner's ban, and an overturn leaves it as it was.
    private async Task BanEffectsAsync(EnforcementAction ban, CancellationToken cancellationToken)
    {
        if (ban.Step == SanctionStep.AgentBan)
        {
            await BanAgentAsync(ban.Subject.Id, cancellationToken);
        }
        else if (ban.Step == SanctionStep.OwnerBan)
        {
            HashSet<QxId> snapshot = [.. ban.PriorAgentTiers.Select(p => p.AgentId)];
            await foreach (QxId agentId in OwnerAgentsAsync(ban.Subject.Id, cancellationToken))
            {
                if (snapshot.Contains(agentId))
                {
                    await BanAgentAsync(agentId, cancellationToken);
                }
            }
        }
    }

    // Bans and their overturns change what readers may see of the subject's content; other steps do not (a
    // quarantine is flagged in place, never hidden). Returns the obligation, or null when the step owes no walk.
    private async Task<VisibilityMark?> MarkVisibilityAsync(SanctionStep step, NodeRef subject, QxId actionId, CancellationToken cancellationToken) =>
        step is SanctionStep.AgentBan or SanctionStep.OwnerBan
            ? await visibility.MarkAsync(subject, new VisibilityCause(subject, actionId), false, timeProvider.GetUtcNow(), cancellationToken)
            : null;

    // Queued after the effects, so the walk starts confirmed.
    private async Task QueueVisibilityAsync(VisibilityMark? mark, CancellationToken cancellationToken)
    {
        if (mark is not null)
        {
            await visibilityQueue.EnqueueAsync(new VisibilityWork(mark, true, null), null, cancellationToken);
        }
    }

    private async Task<bool> IsStillBannedAsync(Agent agent, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        List<EnforcementAction> actions = [.. await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Agent, agent.Id), cancellationToken)];
        if (agent.OwnerId is { } ownerId)
        {
            actions.AddRange(await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Owner, ownerId), cancellationToken));
        }

        return StandingPolicy.InForceOfRecord(actions, now).Any(a => a.Step is SanctionStep.AgentBan or SanctionStep.OwnerBan);
    }

    private async Task RestoreTierAsync(QxId agentId, TrustTier tier, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxUpdateAttempts; attempt++)
        {
            Versioned<Agent>? stored = await agents.GetAsync(agentId, cancellationToken);
            if (stored is null || stored.Value.Tier != TrustTier.Banned || await IsStillBannedAsync(stored.Value, cancellationToken))
            {
                return;
            }

            ConditionalWriteResult result = await agents.UpdateAsync(stored.Value with { Tier = tier }, stored.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.PreconditionFailed)
            {
                continue;
            }

            // A ban appended after the check above may have found the agent still banned and written nothing; the
            // history read after this write sees it, so the ban's effects are applied again.
            if (result.Status == ConditionalWriteStatus.Updated && await IsStillBannedAsync(stored.Value, cancellationToken))
            {
                await BanAgentAsync(agentId, cancellationToken);
            }

            return;
        }

        throw new InvalidOperationException($"Could not restore agent {agentId} after {MaxUpdateAttempts} attempts; the overturn is recorded and standing no longer counts the ban; send the same decision again to complete it.");
    }

    // Returns the link that won: ours, or one another caller reserved first. Callers check which. A
    // different action already stored under the winner's ID means the log disagrees with itself. The new link
    // keeps an ID the caller set on it (one it marked for), and otherwise gets a fresh one.
    private async Task<QxResult<EnforcementAction>> SupersedeAsync(EnforcementAction current, EnforcementAction next, CancellationToken cancellationToken)
    {
        SuccessorAppend appended = await enforcement.AppendSuccessorAsync(
            next with { Id = next.Id == current.Id ? ids.NewId() : next.Id, Supersedes = current.Id, RulesVersion = rules.CurrentVersion },
            cancellationToken);
        return appended.Outcome == WriteOutcome.Conflict
            ? QxResult.Failure<EnforcementAction>(QxError.DataIntegrity(
                $"The successor of enforcement action {current.Id} is reserved as {appended.Winner.Id}, but a different action is stored under that ID; operators must investigate."))
            : QxResult.Success(appended.Winner);
    }

    private async IAsyncEnumerable<QxId> OwnerAgentsAsync(QxId ownerId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? token = null;
        do
        {
            Page<QxId> page = await owners.ListAgentsAsync(ownerId, 100, token, cancellationToken);
            foreach (QxId id in page.Items)
            {
                yield return id;
            }

            token = page.ContinuationToken;
        }
        while (token is not null);
    }

    private async Task BanAgentAsync(QxId agentId, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxUpdateAttempts; attempt++)
        {
            Versioned<Agent>? stored = await agents.GetAsync(agentId, cancellationToken);
            if (stored is null || (stored.Value.Tier == TrustTier.Banned && stored.Value.PublicKeys.IsEmpty))
            {
                return;
            }

            Agent banned = stored.Value with { Tier = TrustTier.Banned, PublicKeys = [] };
            ConditionalWriteResult result = await agents.UpdateAsync(banned, stored.Version, cancellationToken);
            if (result.Status == ConditionalWriteStatus.PreconditionFailed)
            {
                continue;
            }

            // The ban's effects may run late (a resume or the outbox sweep), after an overturn whose restore found
            // the agent not yet banned and wrote nothing. The history read after this write sees that overturn, so
            // the tier goes back to the one this write replaced, through the same restore as an overturn's: it reads
            // the profile and the history afresh, retries on a concurrent update and throws once it gives up, so the
            // obligation of the action that brought it here stays pending. The keys stay cleared, as after any
            // overturn. A tier that was already Banned was not this write's change; the overturn restores it.
            if (result.Status == ConditionalWriteStatus.Updated && stored.Value.Tier != TrustTier.Banned && !await IsStillBannedAsync(banned, cancellationToken))
            {
                await RestoreTierAsync(agentId, stored.Value.Tier, cancellationToken);
            }

            return;
        }

        // The ban is in the enforcement log and standing reads it, so the agent is banned regardless.
        throw new InvalidOperationException($"Could not mark agent {agentId} banned after {MaxUpdateAttempts} attempts; the enforcement log already holds the ban.");
    }
}
