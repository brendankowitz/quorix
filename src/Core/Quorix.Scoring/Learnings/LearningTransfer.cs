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

    /// <summary>Most contexts the exact search examines.</summary>
    public const int MaxExactContexts = 32;

    /// <summary>
    /// True when the learning is adopted in at least five pairwise unrelated contexts, where unrelated
    /// means sharing fewer than four of the seven dimensions (not neighbours).
    /// </summary>
    /// <remarks>
    /// The search is bounded. A greedy pass over all contexts runs first (a found set is proof). If it
    /// fails, an exact search runs over the first <see cref="MaxExactContexts"/> distinct contexts in input
    /// order, which costs at most C(32, 5) ≈ 200,000 checks. Beyond 32 contexts a qualifying set that the
    /// greedy pass misses and that lies outside the first 32 can be missed, so callers should pass the
    /// contexts in a stable order (for example by adoption date).
    /// </remarks>
    public static bool IsGeneral(IEnumerable<Context> adoptedContexts)
    {
        ArgumentNullException.ThrowIfNull(adoptedContexts);
        Context[] all = [.. adoptedContexts.Distinct()];
        if (all.Length < GeneralContexts)
        {
            return false;
        }

        List<Context> greedy = [];
        foreach (Context candidate in all)
        {
            if (greedy.All(c => c.SharedDimensions(candidate) < Context.NeighbourThreshold))
            {
                greedy.Add(candidate);
                if (greedy.Count == GeneralContexts)
                {
                    return true;
                }
            }
        }

        Context[] contexts = all.Length > MaxExactContexts ? all[..MaxExactContexts] : all;
        return Extend([], 0);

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
