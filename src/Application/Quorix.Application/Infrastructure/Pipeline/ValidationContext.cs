// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Markets;

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>What request validation may consult: the acceptance time and the market calendars.</summary>
/// <param name="Now">The time the request is being accepted.</param>
/// <param name="Deadlines">Maps claim dates to market deadlines.</param>
public sealed record ValidationContext(DateTimeOffset Now, IClaimDeadlines Deadlines);
