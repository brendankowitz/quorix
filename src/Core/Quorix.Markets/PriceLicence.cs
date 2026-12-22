// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>What a data licence lets Quorix do with a provider's prices.</summary>
/// <param name="Display">Prices may be shown to readers.</param>
/// <param name="Derived">Prices may feed derived data such as verdicts and scores.</param>
/// <param name="Observation">
/// The single value that decided a claim (its close, or the return computed from closes) may be shown beside the
/// verdict with the source's attribution, though the prices themselves may not be (<paramref name="Display"/> covers
/// it too). Off unless the terms permit it; A1 permits it for the ECB's reference rates.
/// </param>
public sealed record PriceLicence(bool Display, bool Derived, bool Observation = false)
{
    /// <summary>No rights: claims in the market stay unscored.</summary>
    public static PriceLicence None { get; } = new(false, false);

    /// <summary>Every right; for fixtures and development data only.</summary>
    public static PriceLicence Full { get; } = new(true, true, true);

    /// <summary>Whether a claim's deciding value may be shown: with display rights, or the observation right alone.</summary>
    public bool ShowsObservation => Display || Observation;
}
