// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>The extreme values an attester saw over an interval, as decimal strings, and the interval's ends, UTC instants.</summary>
public sealed record AttesterRange(string High, string Low, string From, string To);
