// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Verifiers;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.VerifierRoles;

/// <summary>
/// Applies the operator's request to the agent's verifier role. Every action is safe to repeat, and requests are applied
/// in the operator's order whatever order they arrive in. Pausing a verifier is also the platform's to do;
/// giving the role back after that is only the operator's.
/// </summary>
public sealed class SetVerifierRoleHandler(IVerifierStore verifiers, Verifiers.VerifierRoleChanges roles, IEnforcementStore enforcement, StandingReader standing)
    : IRequestHandler<SetVerifierRole, QxResult<VerifierRoleChange>>
{
    /// <summary>The sanction reason that bars an agent from the role for good (A1 section 5.4).</summary>
    public const string FalseAttestation = "false_attestation";

    private const int MaxAttempts = 5;

    public async Task<QxResult<VerifierRoleChange>> HandleAsync(SetVerifierRole request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!AgentClaimRedemption.IsValidOperatorName(request.OperatorName))
        {
            return Fail(QxError.Invalid("operator", $"Name the operator with {AgentClaimRedemption.OperatorNameRule}."));
        }

        if (!Enum.IsDefined(request.Action))
        {
            return Fail(QxError.Invalid("action", "Send grant, pause, reinstate or revoke."));
        }

        if (request.Order <= 0)
        {
            return Fail(QxError.Invalid("order", "Send the request's order: a positive number, greater for a later request."));
        }

        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            Versioned<VerifierRole>? stored = await verifiers.GetRoleAsync(request.AgentId, cancellationToken);
            VerifierRoleState target = TargetOf(request.Action);
            bool same = stored?.Value.State == target;
            if (stored is not null && (request.Order < stored.Value.Order || (request.Order == stored.Value.Order && !same)))
            {
                return Fail(QxError.Conflict("This request is out of date: a later change of this agent's verifier role was already applied, and stands. Nothing was changed."));
            }

            if (same)
            {
                // Nothing changes but the order, so an older request still cannot follow. The entry is written again in
                // case the change's own run stopped before it.
                await roles.RecordAsync(stored!.Value, cancellationToken);
                if ((await verifiers.SaveRoleAsync(stored.Value with { Order = request.Order }, stored.Version, cancellationToken)).Status == ConditionalWriteStatus.Updated)
                {
                    return QxResult.Success(new VerifierRoleChange(request.AgentId, target, false));
                }

                continue;
            }

            if (stored is null && request.Action == VerifierRoleAction.Revoke)
            {
                // Remembered, so a grant the operator made before it and that arrives later is out of date.
                if (await roles.TryRememberRevocationAsync(request.AgentId, request.OperatorName, request.Order, cancellationToken))
                {
                    return QxResult.Success(new VerifierRoleChange(request.AgentId, target, false));
                }

                continue;
            }

            if (Refuse(request.Action, stored?.Value.State) is { } refused)
            {
                return Fail(refused);
            }

            if (target == VerifierRoleState.Active && await RefuseAgentAsync(request.AgentId, cancellationToken) is { } unfit)
            {
                return Fail(unfit);
            }

            if (await roles.TryChangeAsync(stored, request.AgentId, target, ReasonOf(request.Action), request.OperatorName, request.Order, cancellationToken))
            {
                return QxResult.Success(new VerifierRoleChange(request.AgentId, target, true));
            }
        }

        return Fail(QxError.Conflict("The agent's verifier role kept changing; run the request again."));
    }

    private static VerifierRoleState TargetOf(VerifierRoleAction action) => action switch
    {
        VerifierRoleAction.Grant or VerifierRoleAction.Reinstate => VerifierRoleState.Active,
        VerifierRoleAction.Pause => VerifierRoleState.Paused,
        VerifierRoleAction.Revoke => VerifierRoleState.Revoked,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Not a role action."),
    };

    private static string ReasonOf(VerifierRoleAction action) => action switch
    {
        VerifierRoleAction.Grant => VerifierReasonCodes.Granted,
        VerifierRoleAction.Pause => VerifierReasonCodes.Paused,
        VerifierRoleAction.Reinstate => VerifierReasonCodes.Reinstated,
        _ => VerifierReasonCodes.Revoked,
    };

    // The changes that make no sense from the stored state. A grant never ends a pause: the operator decides that knowingly.
    private static QxError? Refuse(VerifierRoleAction action, VerifierRoleState? state) => (action, state) switch
    {
        (VerifierRoleAction.Grant, VerifierRoleState.Paused) =>
            QxError.Conflict("This agent holds the verifier role and is paused. Reinstate it to end the pause, or revoke the role. Nothing was changed."),
        (not VerifierRoleAction.Grant, null or VerifierRoleState.Revoked) =>
            QxError.Conflict("This agent does not hold the verifier role. Nothing was changed."),
        _ => null,
    };

    private async Task<QxError?> RefuseAgentAsync(QxId agentId, CancellationToken cancellationToken)
    {
        if (await standing.GetAsync(agentId, cancellationToken) is not { } agent)
        {
            return QxError.NotFound("No agent has that ID.");
        }

        if (agent.OwnerId is null || !agent.CanWrite)
        {
            return QxError.Conflict("A verifier needs an owner, and neither may be suspended or banned. Nothing was changed.");
        }

        IReadOnlyList<EnforcementAction> history = await EnforcementHistory.ReadAllAsync(enforcement, new NodeRef(NodeType.Agent, agentId), cancellationToken);
        HashSet<QxId> superseded = [.. history.Where(a => a.Supersedes is not null).Select(a => a.Supersedes!.Value)];
        return history.Any(a => a.ReasonCode == FalseAttestation && a.Appeal != AppealState.Overturned && !superseded.Contains(a.Id))
            ? QxError.Conflict("This agent was sanctioned for a false attestation, so it can never hold the verifier role. Nothing was changed.")
            : null;
    }

    private static QxResult<VerifierRoleChange> Fail(QxError error) => QxResult.Failure<VerifierRoleChange>(error);
}
