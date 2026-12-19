// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Safety.Classification;

namespace Quorix.Application.Infrastructure.Behaviors;

/// <summary>Reason codes for the notice recorded when an agent echoes a canary token.</summary>
public static class CanaryReasonCodes
{
    /// <summary>The prefix every canary reason code starts with; the canary's ID follows.</summary>
    public const string Prefix = "canary_hit";

    /// <summary>The reason code for a hit on <paramref name="canary"/>, such as <c>canary_hit_echo_token</c>.</summary>
    /// <param name="canary">The canary that was echoed.</param>
    /// <returns>A lower-case reason code of at most 40 characters.</returns>
    public static string For(CanaryItem canary)
    {
        ArgumentNullException.ThrowIfNull(canary);
        return Prefix + "_" + canary.Id.Replace('-', '_');
    }
}
