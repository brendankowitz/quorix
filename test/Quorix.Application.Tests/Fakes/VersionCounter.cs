// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Tests.Fakes;

/// <summary>Issues fresh concurrency tokens for the fakes.</summary>
internal static class VersionCounter
{
    private static long _next;

    public static VersionToken Next() => new(Interlocked.Increment(ref _next).ToString(System.Globalization.CultureInfo.InvariantCulture));
}
