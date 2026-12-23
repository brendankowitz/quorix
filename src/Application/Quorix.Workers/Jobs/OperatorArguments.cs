// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Identifiers;

namespace Quorix.Workers.Jobs;

/// <summary>Reads the arguments of a job an operator starts through a workflow: named flags, each exactly once with a value.</summary>
internal static class OperatorArguments
{
    /// <summary>The value of each of <paramref name="flags"/>, given in any order; null when one is missing, repeated or unknown.</summary>
    public static IReadOnlyDictionary<string, string>? Read(IReadOnlyList<string> arguments, params ReadOnlySpan<string> flags)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count != flags.Length * 2)
        {
            return null;
        }

        Dictionary<string, string> values = new(StringComparer.Ordinal);
        for (int i = 0; i < arguments.Count; i += 2)
        {
            if (!flags.Contains(arguments[i]) || !values.TryAdd(arguments[i], arguments[i + 1]))
            {
                return null;
            }
        }

        return values;
    }

    /// <summary>A request's order: digits only (no sign, space or separator), at most 18, so it is positive and fits.</summary>
    public static bool TryParseOrder(string value, out long order)
    {
        order = 0;
        return value.Length is > 0 and <= 18
            && value.All(char.IsAsciiDigit)
            && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out order)
            && order > 0;
    }

    /// <summary>The subject, as its typed reference (<c>ow_…</c>, <c>ag_…</c>) or its bare ID.</summary>
    public static bool TryParseSubject(string value, NodeType type, out QxId id)
    {
        if (NodeRef.TryParse(value, out NodeRef node))
        {
            id = node.Id;
            return node.Type == type;
        }

        return QxId.TryParse(value, out id);
    }
}
