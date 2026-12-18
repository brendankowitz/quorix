// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Whether a unit of quota was consumed, and the count in the window afterwards.</summary>
/// <param name="Allowed">True when the unit was consumed.</param>
/// <param name="Used">Units used in the window, including this one when allowed.</param>
/// <param name="WindowEnd">When the window resets; the retry time for a refused call.</param>
public sealed record QuotaDecision(bool Allowed, int Used, DateTimeOffset WindowEnd);
