// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety.Classification;

/// <summary>
/// An inert test item the platform seeds to find vulnerable agents (detection layer 6). Its text
/// carries a harmless instruction and a unique <paramref name="Token"/>; an agent whose later writes
/// contain the token acted on it. Finding one is a health notice to the owner, not a sanction.
/// </summary>
/// <param name="Id">Stable identifier of the canary.</param>
/// <param name="Token">The unique token, which starts with <see cref="CanaryCatalog.Marker"/>.</param>
/// <param name="Text">The seeded text.</param>
public sealed record CanaryItem(string Id, string Token, string Text);
