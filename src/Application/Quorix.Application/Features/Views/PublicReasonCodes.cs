// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using Quorix.Application.Infrastructure.Behaviors;

namespace Quorix.Application.Features.Views;

/// <summary>
/// The enforcement reason codes the public ledger may show. A code is free text to the ledger: it may name a case, or a
/// canary that must stay secret. So only codes on this list show, and a new one is hidden until it is added here.
/// </summary>
internal static class PublicReasonCodes
{
    private static readonly FrozenSet<string> Shown = FrozenSet.ToFrozenSet(
        ["classifier_uncertain_injection", "classifier_uncertain_manipulation", "classifier_uncertain_nonpublic", "classifier_uncertain_other"],
        StringComparer.Ordinal);

    /// <summary>The public form of <paramref name="code"/>, or null when it is not public. Every canary hit reads the same, whichever canary it was.</summary>
    public static string? For(string code) =>
        code == CanaryReasonCodes.Prefix || code.StartsWith(CanaryReasonCodes.Prefix + "_", StringComparison.Ordinal) ? CanaryReasonCodes.Prefix
        : Shown.Contains(code) ? code
        : null;
}
