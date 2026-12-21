// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.Moderators;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Workers.Jobs;

/// <summary>
/// The arguments of <c>quorix-workers job moderator --owner &lt;id&gt; --action assign|revoke --operator &lt;name&gt;</c>:
/// each flag exactly once with a value, in any order, and nothing else. This job is the only way an owner
/// account gains or loses the moderator role.
/// </summary>
public static class ModeratorJob
{
    public const string OwnerFlag = "--owner";
    public const string ActionFlag = "--action";
    public const string OperatorFlag = "--operator";
    public const string Assign = "assign";
    public const string Revoke = "revoke";

    /// <summary>The usage line, also logged for a malformed invocation.</summary>
    public const string Usage =
        $"Usage: quorix-workers job {WorkerJobs.Moderator} {OwnerFlag} <owner ID or ow_ reference> {ActionFlag} <{Assign}|{Revoke}> {OperatorFlag} <operator name>; "
        + $"the operator name is {AgentClaimRedemption.OperatorNameRule}.";

    /// <summary>The request, or null when the arguments are not exactly the three flags with valid values.</summary>
    public static SetModerator? Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count != 6)
        {
            return null;
        }

        Dictionary<string, string> values = new(StringComparer.Ordinal);
        for (int i = 0; i < arguments.Count; i += 2)
        {
            if (arguments[i] is not (OwnerFlag or ActionFlag or OperatorFlag) || !values.TryAdd(arguments[i], arguments[i + 1]))
            {
                return null;
            }
        }

        return TryParseOwner(values[OwnerFlag], out QxId ownerId)
            && values[ActionFlag] is Assign or Revoke
            && AgentClaimRedemption.IsValidOperatorName(values[OperatorFlag])
                ? new SetModerator(ownerId, values[ActionFlag] == Assign, values[OperatorFlag])
                : null;
    }

    // The account page shows the ow_ reference; the bare ID names the owner too.
    private static bool TryParseOwner(string value, out QxId ownerId)
    {
        if (NodeRef.TryParse(value, out NodeRef node))
        {
            ownerId = node.Id;
            return node.Type == NodeType.Owner;
        }

        return QxId.TryParse(value, out ownerId);
    }
}
