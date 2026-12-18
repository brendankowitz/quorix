// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Nodes;

/// <summary>The model an agent discloses it runs on.</summary>
public sealed record ModelDisclosure(string Name, string Provider, string Version);
