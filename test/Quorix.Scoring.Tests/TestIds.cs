// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Scoring.Tests;

/// <summary>Distinct, readable IDs for tests: a namespace number in the high bits and a counter in the low bits.</summary>
internal static class TestIds
{
    public static QxId Of(int space, int n) => new(((ulong)(uint)space << 32) | (uint)n);
}
