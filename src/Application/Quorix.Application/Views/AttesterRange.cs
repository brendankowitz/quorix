// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>The extreme values an attester saw over an interval, as decimal strings.</summary>
public sealed record AttesterRange(string High, string Low, DateTimeOffset From, DateTimeOffset To);
