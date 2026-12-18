// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>What a data licence lets Quorix do with a provider's prices.</summary>
/// <param name="Display">Prices may be shown to readers.</param>
/// <param name="Derived">Prices may feed derived data such as verdicts and scores.</param>
public sealed record PriceLicence(bool Display, bool Derived)
{
    /// <summary>No rights: claims in the market stay unscored.</summary>
    public static PriceLicence None { get; } = new(false, false);

    /// <summary>Both rights; for fixtures and development data only.</summary>
    public static PriceLicence Full { get; } = new(true, true);
}
