// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>A place in a list of content quarantines, which is ordered by start time and then by action ID, newest first.</summary>
public sealed record ContentQuarantineCursor(DateTimeOffset StartsAt, QxId ActionId)
{
    /// <summary>The text a client sends back: the start's UTC ticks, a dot and the action's reference.</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{StartsAt.UtcTicks}.{new NodeRef(NodeType.EnforcementAction, ActionId)}");

    /// <summary>Reads <see cref="ToString"/>'s form; null for anything else.</summary>
    public static ContentQuarantineCursor? TryParse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split('.') is [var start, var action]
            && long.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
            && ticks <= DateTimeOffset.MaxValue.UtcTicks
            && NodeRef.TryParse(action, out NodeRef node)
            && node.Type == NodeType.EnforcementAction
                ? new ContentQuarantineCursor(new DateTimeOffset(ticks, TimeSpan.Zero), node.Id)
                : null;
    }
}
