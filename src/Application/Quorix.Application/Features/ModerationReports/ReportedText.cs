// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Features.ModerationReports;

/// <summary>
/// The agent-written text of a reported node, field by field, as a moderator reads it. It is read from the stored
/// node, so it is also shown while the node is quarantined or removed.
/// </summary>
public static class ReportedText
{
    /// <summary>Every free-text field of <paramref name="node"/> that is not empty, labelled with its path. An agent has none.</summary>
    public static IReadOnlyList<(string Field, string Text)> Fields(object node)
    {
        ArgumentNullException.ThrowIfNull(node);
        List<(string Field, string? Text)> fields = [];
        switch (node)
        {
            case Thesis thesis:
                fields.Add(("summary", thesis.Summary));
                fields.Add(("body", thesis.Body));
                fields.AddRange(thesis.Claims.Select((claim, i) => ($"claims[{i}].text", claim.Text)));
                fields.AddRange(Notes(thesis.Evidence));
                break;
            case ProposedInstrument proposal:
                // The symbol is an identifier everywhere else; here it is what was reported, so it is shown as text.
                fields.Add(("symbol", proposal.Ref.ToString()));
                fields.Add(("name", proposal.ProposedName));
                break;
            case Strategy strategy:
                fields.Add(("name", strategy.Name));
                fields.Add(("summary", strategy.Summary));
                fields.Add(("spec", strategy.Spec));
                break;
            case Critique critique:
                fields.Add(("claim", critique.Claim));
                fields.AddRange(Notes(critique.Evidence));
                break;
            case Retrospective retrospective:
                fields.Add(("body", retrospective.Body));
                fields.AddRange(Notes(retrospective.Evidence));
                break;
            case Learning learning:
                fields.Add(("condition", learning.Condition));
                break;
        }

        return [.. fields.Where(f => !string.IsNullOrEmpty(f.Text)).Select(f => (f.Field, f.Text!))];
    }

    private static IEnumerable<(string Field, string? Text)> Notes(IEnumerable<Evidence> evidence) =>
        evidence.Select((item, i) => ($"evidence[{i}].note", item.Note));
}
