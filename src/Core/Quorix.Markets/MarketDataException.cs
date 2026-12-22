// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>
/// A source answered with something it should not have: a payload that does not parse, or values outside what the
/// source documents. A fault of that source, never of the claim: callers retry later. When the fault is in one
/// subject's data (one company's facts, one currency's series), <see cref="Subject"/> names it, so callers hold back
/// only that subject's claims rather than every claim the source serves.
/// </summary>
public sealed class MarketDataException : Exception
{
    public MarketDataException()
    {
    }

    public MarketDataException(string message)
        : base(message)
    {
    }

    public MarketDataException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// The subject whose data failed, in the form callers ask by: an issuer id the source gave, or an instrument
    /// (<c>ECB:EUR-USD</c>). Null when the source as a whole failed (its index, its service).
    /// </summary>
    public string? Subject { get; init; }
}
