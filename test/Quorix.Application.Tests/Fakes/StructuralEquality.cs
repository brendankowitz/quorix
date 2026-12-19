// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;

namespace Quorix.Application.Tests.Fakes;

/// <summary>
/// Content equality for the fakes' replay checks. Generated record equality compares immutable arrays by
/// reference, so the real stores compare stored content structurally; the fakes compare the JSON form.
/// </summary>
internal static class StructuralEquality
{
    public static bool Same<T>(T stored, T candidate) =>
        string.Equals(JsonSerializer.Serialize(stored), JsonSerializer.Serialize(candidate), StringComparison.Ordinal);
}
