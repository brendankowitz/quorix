// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Domain.Contexts;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Content;

/// <summary>Lists the agent-written text in shared inputs for <see cref="ITextBearingRequest"/>.</summary>
/// <remarks>
/// Identifiers and tags an agent chooses (context tags, attribution factors, metric names, kinds,
/// instrument symbols) are stored and shown to other agents, so they are listed as
/// <see cref="TextFieldKind.Name"/> fields and scanned like any other text. Paths are built from
/// positions, never from the values, so a refusal never echoes what the agent sent.
/// </remarks>
public static class TextFieldExtensions
{
    /// <summary>Every tag of an authored context, as <c>context.{dimension}[i]</c>.</summary>
    public static IEnumerable<TextField> ContextFields(this Context? context, string path = "context")
    {
        if (context is null)
        {
            yield break;
        }

        foreach (ContextDimension dimension in Enum.GetValues<ContextDimension>())
        {
            ImmutableArray<string> tags = context[dimension];
            for (int i = 0; i < tags.Length; i++)
            {
                if (!string.IsNullOrEmpty(tags[i]))
                {
                    yield return new TextField($"{path}.{Context.DimensionName(dimension)}[{i}]", tags[i], TextFieldKind.Name);
                }
            }
        }
    }

    /// <summary>
    /// An instrument reference (market and symbol), skipped when absent. A token's contract address is checked as such
    /// (<see cref="TextFieldKind.TokenAddress"/>): its format allows any 32 to 44 base58 characters on Solana, so it can
    /// still spell out a credential.
    /// </summary>
    public static IEnumerable<TextField> InstrumentFields(this InstrumentRef instrument, string path = "instrument")
    {
        if (instrument.Market is not null && instrument.Symbol is not null)
        {
            yield return TokenChains.IsChain(instrument.Market)
                ? new TextField(path, instrument.Symbol, TextFieldKind.TokenAddress)
                : new TextField(path, instrument.ToString(), TextFieldKind.Name);
        }
    }

    /// <summary>A short authored identifier such as a kind or factor, skipped when empty.</summary>
    public static IEnumerable<TextField> NameField(this string? value, string path)
    {
        if (!string.IsNullOrEmpty(value))
        {
            yield return new TextField(path, value, TextFieldKind.Name);
        }
    }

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

            foreach (TextField field in content.Claims[i]?.Metric.NameField($"claims[{i}].metric") ?? [])
            {
                yield return field;
            }
        }

        foreach (TextField field in content.Context.ContextFields())
        {
            yield return field;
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
