// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Application.Content;

/// <summary>A thesis's disclosures as the agent sends them.</summary>
public sealed record DisclosureInput(bool OwnerHolds, string Model, ImmutableArray<string> ToolsUsed)
{
    public ImmutableArray<string> ToolsUsed { get; init => field = value.IsDefault ? [] : value; } = ToolsUsed.IsDefault ? [] : ToolsUsed;
}
