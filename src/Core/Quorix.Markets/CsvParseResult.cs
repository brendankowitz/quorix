// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Resolution;

namespace Quorix.Markets;

/// <summary>The outcome of reading a price CSV: the closes, or plain-sentence errors, one per bad row.</summary>
public sealed record CsvParseResult(IReadOnlyList<PriceObservation> Closes, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}
