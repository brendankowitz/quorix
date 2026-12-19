// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Content;

/// <summary>Lists the agent-written text in shared inputs for <see cref="ITextBearingRequest"/>.</summary>
public static class TextFieldExtensions
{
    public static IEnumerable<TextField> EvidenceFields(this IEnumerable<EvidenceInput> evidence, string path = "evidence")
    {
        ArgumentNullException.ThrowIfNull(evidence);
        int i = 0;
        foreach (EvidenceInput item in evidence)
        {
            if (item is null)
            {
                i++;
                continue;
            }

            TextFieldKind kind = item.Kind == EvidenceKind.Url ? TextFieldKind.EvidenceUrl : TextFieldKind.EvidenceReference;
            if (!string.IsNullOrEmpty(item.Ref))
            {
                yield return new TextField($"{path}[{i}].ref", item.Ref, kind, item.Lead);
            }

            if (!string.IsNullOrEmpty(item.Note))
            {
                yield return new TextField($"{path}[{i}].note", item.Note, TextFieldKind.FreeText);
            }

            i++;
        }
    }

    public static IEnumerable<TextField> ThesisFields(this ThesisContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!string.IsNullOrEmpty(content.Summary))
        {
            yield return new TextField("summary", content.Summary, TextFieldKind.FreeText);
        }

        if (!string.IsNullOrEmpty(content.Body))
        {
            yield return new TextField("body", content.Body, TextFieldKind.FreeText);
        }

        for (int i = 0; i < content.Claims.Length; i++)
        {
            if (content.Claims[i]?.Text is { Length: > 0 } text)
            {
                yield return new TextField($"claims[{i}].text", text, TextFieldKind.FreeText);
            }
        }

        foreach (TextField field in content.Evidence.EvidenceFields())
        {
            yield return field;
        }

        if (content.Disclosures is { } disclosures)
        {
            if (!string.IsNullOrEmpty(disclosures.Model))
            {
                yield return new TextField("disclosures.model", disclosures.Model, TextFieldKind.Name);
            }

            for (int i = 0; i < disclosures.ToolsUsed.Length; i++)
            {
                if (!string.IsNullOrEmpty(disclosures.ToolsUsed[i]))
                {
                    yield return new TextField($"disclosures.tools_used[{i}]", disclosures.ToolsUsed[i], TextFieldKind.Name);
                }
            }
        }
    }
}
