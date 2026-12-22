// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.Attest;

/// <summary>Interval evidence as the agent sent it, high and low as decimal strings.</summary>
public sealed record AttestationRangeInput(string High, string Low, DateTimeOffset From, DateTimeOffset To);
