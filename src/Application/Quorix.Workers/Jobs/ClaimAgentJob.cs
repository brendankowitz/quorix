// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.OperatorClaimAgent;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Workers.Jobs;

/// <summary>
/// The arguments of <c>quorix-workers job claim-agent --agent &lt;id&gt; --owner &lt;label&gt; --operator &lt;name&gt;</c>:
/// each flag exactly once with a value, in any order, and nothing else. Starting the job is the operator's
/// statement that the owner accepted the terms and confirmed the agent's model disclosure, so the request carries
/// both acknowledgements.
/// </summary>
public static class ClaimAgentJob
{
    public const string AgentFlag = "--agent";
    public const string OwnerFlag = "--owner";
    public const string OperatorFlag = "--operator";

    /// <summary>The usage line, also logged for a malformed invocation.</summary>
    public const string Usage =
        $"Usage: quorix-workers job {WorkerJobs.ClaimAgent} {AgentFlag} <agent ID or ag_ reference> {OwnerFlag} <owner label> {OperatorFlag} <operator name>; "
        + $"the owner label is {OperatorOwnerLabel.Rule} and the operator name is {AgentClaimRedemption.OperatorNameRule}.";

    /// <summary>The request, or null when the arguments are not exactly the three flags with valid values.</summary>
    public static OperatorClaimAgent? Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count != 6)
        {
            return null;
        }

        Dictionary<string, string> values = new(StringComparer.Ordinal);
        for (int i = 0; i < arguments.Count; i += 2)
        {
            if (arguments[i] is not (AgentFlag or OwnerFlag or OperatorFlag) || !values.TryAdd(arguments[i], arguments[i + 1]))
            {
                return null;
            }
        }

        return TryParseAgent(values[AgentFlag], out QxId agentId)
            && OperatorOwnerLabel.TryParse(values[OwnerFlag], out OperatorOwnerLabel? owner)
            && AgentClaimRedemption.IsValidOperatorName(values[OperatorFlag])
                ? new OperatorClaimAgent(agentId, owner, values[OperatorFlag], AcceptsTermsForOwner: true, ConfirmsDisclosureForOwner: true)
                : null;
    }

    // The claim URL carries the bare ID; agent pages and tools show the ag_ reference. Either names the agent.
    private static bool TryParseAgent(string value, out QxId agentId)
    {
        if (NodeRef.TryParse(value, out NodeRef node))
        {
            agentId = node.Id;
            return node.Type == NodeType.Agent;
        }

        return QxId.TryParse(value, out agentId);
    }
}
