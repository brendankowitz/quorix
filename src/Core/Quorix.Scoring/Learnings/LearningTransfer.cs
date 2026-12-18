// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;

namespace Quorix.Scoring.Learnings;

/// <summary>How a learning adopted in some contexts carries to others.</summary>
public static class LearningTransfer
{
    /// <summary>Unrelated contexts a learning must be adopted in to be labelled general.</summary>
    public const int GeneralContexts = 5;

    /// <summary>
    /// True when the learning is adopted in a neighbouring context (sharing at least four of seven
    /// dimensions), so an untested learning is shown labelled "assumed to transfer".
    /// </summary>
    public static bool IsAssumedToTransfer(Context context, IEnumerable<Context> adoptedContexts)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(adoptedContexts);
        return adoptedContexts.Any(context.IsNeighbourOf);
    }

    /// <summary>
    /// True when the learning is adopted in at least five pairwise unrelated contexts, where unrelated
    /// means sharing fewer than four of the seven dimensions (not neighbours). Exact search.
    /// </summary>
    public static bool IsGeneral(IEnumerable<Context> adoptedContexts)
    {
        ArgumentNullException.ThrowIfNull(adoptedContexts);
        Context[] contexts = [.. adoptedContexts.Distinct()];
        return contexts.Length >= GeneralContexts && Extend([], 0);

        bool Extend(List<Context> chosen, int next)
        {
            if (chosen.Count == GeneralContexts)
            {
                return true;
            }

            for (int i = next; i <= contexts.Length - (GeneralContexts - chosen.Count); i++)
            {
                Context candidate = contexts[i];
                if (chosen.All(c => c.SharedDimensions(candidate) < Context.NeighbourThreshold))
                {
                    chosen.Add(candidate);
                    if (Extend(chosen, i + 1))
                    {
                        return true;
                    }

                    chosen.RemoveAt(chosen.Count - 1);
                }
            }

            return false;
        }
    }
}
