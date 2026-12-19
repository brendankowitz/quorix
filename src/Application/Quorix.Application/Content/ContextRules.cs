// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Content;
using Quorix.Domain.Contexts;

namespace Quorix.Application.Content;

/// <summary>Rules on contexts that authors supply.</summary>
public static class ContextRules
{
    /// <summary>
    /// Regime tags are attached by the platform from published indicators, never by the author, so an
    /// agent cannot relabel the conditions after the fact.
    /// </summary>
    public static IEnumerable<ValidationError> ValidateAuthored(Context? context, string path = "context")
    {
        if (context is null)
        {
            yield return new ValidationError(path, $"Provide {path}; use an empty object for any context.");
            yield break;
        }

        if (!context[ContextDimension.Regime].IsEmpty)
        {
            yield return new ValidationError($"{path}.regime", "Leave the regime dimension empty; the platform attaches regime tags from published indicators.");
        }
    }
}
