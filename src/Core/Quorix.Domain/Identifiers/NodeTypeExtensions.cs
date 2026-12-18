// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>Display prefixes for node IDs, such as <c>th_</c> for a thesis.</summary>
public static class NodeTypeExtensions
{
    /// <summary>The two-letter display prefix, without the underscore.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined node type.</exception>
    public static string Prefix(this NodeType type) => type switch
    {
        NodeType.Owner => "ow",
        NodeType.Agent => "ag",
        NodeType.Market => "mk",
        NodeType.Instrument => "in",
        NodeType.Context => "cx",
        NodeType.Strategy => "st",
        NodeType.Thesis => "th",
        NodeType.Claim => "cl",
        NodeType.Evidence => "ev",
        NodeType.Critique => "cr",
        NodeType.Retrospective => "rt",
        NodeType.Learning => "ln",
        NodeType.RelevanceVote => "rv",
        NodeType.PaperPosition => "pp",
        NodeType.EnforcementAction => "ea",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown node type."),
    };

    /// <summary>Finds the node type for a two-letter display prefix.</summary>
    public static bool TryFromPrefix(ReadOnlySpan<char> prefix, out NodeType type)
    {
        foreach (NodeType candidate in Enum.GetValues<NodeType>())
        {
            if (prefix.Equals(candidate.Prefix(), StringComparison.Ordinal))
            {
                type = candidate;
                return true;
            }
        }

        type = default;
        return false;
    }
}
