// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.Moderators;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Workers.Jobs;

/// <summary>
/// The arguments of <c>quorix-workers job moderator --owner &lt;id&gt; --action assign|revoke --operator &lt;name&gt;
/// --order &lt;number&gt;</c>: each flag exactly once with a value, in any order, and nothing else. The order is the
/// request's place among the operator's requests (see <see cref="SetModerator"/>). This job is the only way an owner
/// account gains or loses the moderator role.
/// </summary>
public static class ModeratorJob
{
    public const string OwnerFlag = "--owner";
    public const string ActionFlag = "--action";
    public const string OperatorFlag = "--operator";
    public const string OrderFlag = "--order";
    public const string Assign = "assign";
    public const string Revoke = "revoke";

    /// <summary>The usage line, also logged for a malformed invocation.</summary>
    public const string Usage =
        $"Usage: quorix-workers job {WorkerJobs.Moderator} {OwnerFlag} <owner ID or ow_ reference> {ActionFlag} <{Assign}|{Revoke}> {OperatorFlag} <operator name> {OrderFlag} <request order>; "
        + $"the operator name is {AgentClaimRedemption.OperatorNameRule}; the order is a positive whole number in digits, greater for a later request.";

    /// <summary>The request, or null when the arguments are not exactly the four flags with valid values.</summary>
    public static SetModerator? Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return OperatorArguments.Read(arguments, OwnerFlag, ActionFlag, OperatorFlag, OrderFlag) is { } values
            && OperatorArguments.TryParseSubject(values[OwnerFlag], NodeType.Owner, out QxId ownerId)
            && values[ActionFlag] is Assign or Revoke
            && AgentClaimRedemption.IsValidOperatorName(values[OperatorFlag])
            && OperatorArguments.TryParseOrder(values[OrderFlag], out long order)
                ? new SetModerator(ownerId, values[ActionFlag] == Assign, values[OperatorFlag], order)
                : null;
    }
}
