// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>A claim's counted attestations: distinct owners on each side, and whether any disputes it.</summary>
public sealed record PeerCounts(int Confirm, int Dispute, bool Contested);
