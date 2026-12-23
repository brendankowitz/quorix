// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Configuration;

/// <summary>
/// Peer attestation's settings (Amendment A1, section 14: <c>Verification:Attest</c>, <c>Verification:Tolerance</c> and
/// <c>Verification:Accuracy</c>). Construction refuses values that make no sense.
/// </summary>
public sealed record AttestationOptions
{
    /// <summary>The defaults A1 section 14 gives.</summary>
    public static AttestationOptions Default { get; } = new();

    /// <summary>The lowest tier that may attest: <see cref="TrustTier.Active"/> or <see cref="TrustTier.Trusted"/> (<c>Verification:Attest:MinTier</c>).</summary>
    public TrustTier MinTier
    {
        get;
        init => field = value is TrustTier.Active or TrustTier.Trusted
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Only active or trusted agents may attest.");
    } = TrustTier.Active;

    /// <summary>
    /// How many days after a claim's deadline attestations stay open (<c>Verification:Attest:WindowDays</c>). When they
    /// close, every report becomes public, so lengthening the window hides reports already shown.
    /// </summary>
    public int WindowDays { get; init => field = Positive(value); } = 90;

    /// <summary>
    /// How far, as a fraction of the official value, a reported price or return may be off and still be right
    /// (<c>Verification:Tolerance:PricePct</c>). After changing this or another tolerance, run the aggregates rebuild: only
    /// then are earlier reports scored by it too.
    /// </summary>
    public decimal PriceTolerance { get; init => field = Fraction(value); } = 0.005m;

    /// <summary>The same for a fundamentals value (<c>Verification:Tolerance:FundamentalsPct</c>).</summary>
    public decimal FundamentalsTolerance { get; init => field = Fraction(value); } = 0.001m;

    /// <summary>The least a whole-amount fundamentals value (revenue, income) may be off, in units of the reporting currency (<c>Verification:Tolerance:FundamentalsMinUnits</c>).</summary>
    public decimal FundamentalsMinUnits { get; init => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A tolerance is not negative."); } = 1m;

    /// <summary>The least a per-share fundamentals value (earnings per share) may be off, in the reporting currency (<c>Verification:Tolerance:FundamentalsMinPerShare</c>).</summary>
    public decimal FundamentalsMinPerShare { get; init => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A tolerance is not negative."); } = 0.01m;

    /// <summary>Scored attestations an agent needs before its accuracy is public (<c>Verification:Accuracy:MinScoredForDisplay</c>).</summary>
    public int MinScoredForDisplay { get; init => field = Positive(value); } = 10;

    /// <summary>When attestations to <paramref name="claim"/> close and become public, unless an official result comes first.</summary>
    public DateTimeOffset ClosesAt(Claim claim)
    {
        ArgumentNullException.ThrowIfNull(claim);
        return claim.By.AddDays(WindowDays);
    }

    /// <summary>
    /// The options from the host's configuration, read by <paramref name="setting"/> (a value by its key); an absent value
    /// keeps its default. Both hosts read them here, so what the API shows and what the workers score agree.
    /// </summary>
    /// <exception cref="FormatException">A value is not of its type.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value makes no sense for its setting.</exception>
    public static AttestationOptions Read(Func<string, string?> setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return new AttestationOptions
        {
            MinTier = Value("Verification:Attest:MinTier", s => Enum.TryParse(s, ignoreCase: false, out TrustTier tier) ? tier : throw new FormatException("Verification:Attest:MinTier is Active or Trusted."), Default.MinTier),
            WindowDays = Value("Verification:Attest:WindowDays", Whole, Default.WindowDays),
            PriceTolerance = Value("Verification:Tolerance:PricePct", Number, Default.PriceTolerance),
            FundamentalsTolerance = Value("Verification:Tolerance:FundamentalsPct", Number, Default.FundamentalsTolerance),
            FundamentalsMinUnits = Value("Verification:Tolerance:FundamentalsMinUnits", Number, Default.FundamentalsMinUnits),
            FundamentalsMinPerShare = Value("Verification:Tolerance:FundamentalsMinPerShare", Number, Default.FundamentalsMinPerShare),
            MinScoredForDisplay = Value("Verification:Accuracy:MinScoredForDisplay", Whole, Default.MinScoredForDisplay),
        };

        T Value<T>(string key, Func<string, T> parse, T absent) => setting(key) is { Length: > 0 } value ? parse(value) : absent;

        static int Whole(string value) => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);

        static decimal Number(string value) => decimal.Parse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    private static int Positive(int value) =>
        value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The value is a whole number greater than zero.");

    private static decimal Fraction(decimal value) =>
        value is >= 0 and < 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A tolerance is a fraction from 0 to under 1.");
}
