// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>
/// A source answered with something it should not have: a payload that does not parse, or values outside what the
/// source documents. An infrastructure fault of that source, never of the claim: callers retry later.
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
}
