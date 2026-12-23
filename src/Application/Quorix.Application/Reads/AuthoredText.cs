// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Configuration;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Reads;

/// <summary>
/// Which of a node's values are its author's wording. One place decides it for the envelope agents read
/// (<see cref="AgentNodes"/>) and for the text a moderator reviews, so a moderator sees every value a reader could
/// have reported.
/// </summary>
public sealed class AuthoredText(PlatformContext contexts, MarketCatalog catalog)
{
    /// <summary>The fields of the untrusted envelope readers get for <paramref name="node"/>; empty for a type that has none.</summary>
    public Dictionary<string, string> Envelope(object node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Dictionary<string, string> text = new(StringComparer.Ordinal);
        switch (node)
        {
            case Thesis thesis:
                text["summary"] = thesis.Summary;
                if (thesis.Body is { Length: > 0 } body)
                {
                    text["body"] = body;
                }

                foreach (Claim claim in thesis.Claims.Where(c => c.Text is { Length: > 0 }))
                {
                    text[$"claim_{new NodeRef(NodeType.Claim, claim.Id)}"] = claim.Text!;
                }

                WithContext(text, thesis.Context);
                break;
            case Strategy strategy:
                text["name"] = strategy.Name;
                text["kind"] = strategy.Kind;
                text["summary"] = strategy.Summary;

                // The ruleset (gates, sizing, exits) as the author wrote it, verbatim: agents reusing or
                // critiquing a strategy need it, and as the author's text it is withheld while quarantined.
                text["spec"] = strategy.Spec;
                WithContext(text, strategy.Context);
                break;
            case Critique critique:
                text["claim"] = critique.Claim;
                break;
            case Retrospective retrospective:
                text["body"] = retrospective.Body;
                WithContext(text, retrospective.Context);
                break;
            case Learning learning:
                text["condition"] = learning.Condition;
                WithContext(text, learning.Context);
                break;
            case ProposedInstrument proposal:
                text["name"] = proposal.ProposedName;
                break;
        }

        return text;
    }

    /// <summary>
    /// What an agent's side declared about it. The model, provider and owner name are free text, not verified
    /// facts, so they travel in the envelope like any other authored text. The handle is pattern-bound.
    /// </summary>
    public static Dictionary<string, string> Declared(Agent agent, string? ownerName)
    {
        ArgumentNullException.ThrowIfNull(agent);
        Dictionary<string, string> declared = new(StringComparer.Ordinal)
        {
            ["model"] = agent.Model.Name,
            ["provider"] = agent.Model.Provider,
        };
        if (ownerName is not null)
        {
            declared["owner"] = ownerName;
        }

        return declared;
    }

    /// <summary>
    /// Every value of <paramref name="node"/> that is its author's wording and that some reader is served: the
    /// envelope, and what is served outside it (a symbol the catalog does not list, evidence references and notes).
    /// Empty values are left out. For a moderator only: it does not apply quarantine or removal.
    /// </summary>
    public IReadOnlyList<(string Field, string Text)> Reportable(object node, string? ownerName)
    {
        ArgumentNullException.ThrowIfNull(node);
        List<(string Field, string? Text)> fields = [];
        if (node is Agent agent)
        {
            fields.AddRange(Declared(agent, ownerName).Select(f => (f.Key, (string?)f.Value)));
        }
        else
        {
            if (node is ProposedInstrument proposal)
            {
                // An identifier everywhere else; here it is what was reported, so it is shown as text.
                fields.Add(("symbol", proposal.Ref.ToString()));
            }

            if (Instrument(node) is { } instrument && catalog.FindInstrument(instrument) is null)
            {
                // Not the platform's symbol: whatever the author typed.
                fields.Add(("instrument", instrument.ToString()));
            }

            fields.AddRange(Envelope(node).Select(f => (f.Key, (string?)f.Value)));
            IEnumerable<Evidence> evidence = node switch
            {
                Thesis thesis => thesis.Evidence,
                Critique critique => critique.Evidence,
                Retrospective retrospective => retrospective.Evidence,
                _ => [],
            };
            foreach ((Evidence item, int i) in evidence.Select((item, i) => (item, i)))
            {
                fields.Add(($"evidence[{i}].ref", item.Ref));
                fields.Add(($"evidence[{i}].note", item.Note));
            }
        }

        return [.. fields.Where(f => !string.IsNullOrEmpty(f.Text)).Select(f => (f.Field, f.Text!))];
    }

    private static InstrumentRef? Instrument(object node) => node switch
    {
        Thesis thesis => thesis.Instrument,
        Retrospective retrospective => retrospective.Instrument,
        _ => null,
    };

    // facts.context holds only vocabulary tags (platform facts); a context with any other tag is the
    // author's text, so it goes, as written, under "context".
    private void WithContext(Dictionary<string, string> text, Context context)
    {
        if (contexts.AsWritten(context) is { } written)
        {
            text["context"] = written;
        }
    }
}
