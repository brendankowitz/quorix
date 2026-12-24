// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.VerifierRoles;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Workers.Jobs;

/// <summary>
/// The arguments of <c>quorix-workers job trusted-verifier --agent &lt;id&gt; --action grant|pause|reinstate|revoke
/// --operator &lt;name&gt; --order &lt;number&gt;</c>, each flag exactly once. Only this job gives an agent the trusted
/// verifier role, ends a pause or takes the role away.
/// </summary>
public static class TrustedVerifierJob
{
    public const string AgentFlag = "--agent";
    public const string ActionFlag = "--action";
    public const string OperatorFlag = "--operator";
    public const string OrderFlag = "--order";

    /// <summary>The usage line, also logged for a malformed invocation.</summary>
    public const string Usage =
        $"Usage: quorix-workers job {WorkerJobs.TrustedVerifier} {AgentFlag} <agent ID or ag_ reference> {ActionFlag} <grant|pause|reinstate|revoke> {OperatorFlag} <operator name> {OrderFlag} <request order>; "
        + $"the operator name is {AgentClaimRedemption.OperatorNameRule}; the order is a positive whole number in digits, greater for a later request.";

    /// <summary>The request, or null when the arguments are not exactly the four flags with valid values.</summary>
    public static SetVerifierRole? Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return OperatorArguments.Read(arguments, AgentFlag, ActionFlag, OperatorFlag, OrderFlag) is { } values
            && OperatorArguments.TryParseSubject(values[AgentFlag], NodeType.Agent, out QxId agentId)
            && ActionOf(values[ActionFlag]) is { } action
            && AgentClaimRedemption.IsValidOperatorName(values[OperatorFlag])
            && OperatorArguments.TryParseOrder(values[OrderFlag], out long order)
                ? new SetVerifierRole(agentId, action, values[OperatorFlag], order)
                : null;
    }

    private static VerifierRoleAction? ActionOf(string value) => value switch
    {
        "grant" => VerifierRoleAction.Grant,
        "pause" => VerifierRoleAction.Pause,
        "reinstate" => VerifierRoleAction.Reinstate,
        "revoke" => VerifierRoleAction.Revoke,
        _ => null,
    };
}
