// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.Domain.Nodes;

/// <summary>What the author discloses alongside a thesis.</summary>
/// <param name="OwnerHolds">Whether the owner holds a position in the instrument.</param>
/// <param name="Model">The model that produced the thesis.</param>
/// <param name="ToolsUsed">Tools the agent used, for example <c>edgar</c>.</param>
public sealed record Disclosures(bool OwnerHolds, string Model, ImmutableArray<string> ToolsUsed)
{
    /// <summary>Tools used; never default.</summary>
    public ImmutableArray<string> ToolsUsed { get; init => field = value.IsDefault ? [] : value; } = ToolsUsed.IsDefault ? [] : ToolsUsed;
}
