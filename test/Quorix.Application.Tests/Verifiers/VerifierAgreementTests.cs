// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Configuration;
using Quorix.Application.Verifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Application.Tests.Verifiers;

/// <summary>When two reports agree, and on what value (Amendment A1, sections 4.4 and 5.3).</summary>
public sealed class VerifierAgreementTests
{
    private static readonly DateTimeOffset By = new(2026, 3, 13, 0, 0, 0, TimeSpan.Zero);

    // The difference may be the tolerance at the midpoint: half a percent for a price; for a fundamentals value 0.1 percent, and at least
    // one unit, or a hundredth per share.
    [Theory]
    [InlineData("price", "99.75", "100.25", true)]
    [InlineData("price", "99.749", "100.251", false)]
    [InlineData("return", "-0.10025", "-0.09975", true)]
    [InlineData("return", "-0.0001", "0.0001", false)]
    [InlineData("revenue", "999500", "1000500", true)]
    [InlineData("revenue", "999499", "1000501", false)]
    [InlineData("revenue", "9.5", "10.5", true)]
    [InlineData("revenue", "9", "11", false)]
    [InlineData("eps_diluted", "0.995", "1.005", true)]
    [InlineData("eps_diluted", "0.99", "1.01", false)]
    public void GivenTwoValuesForTheDeadline_WhenCompared_ThenTheyMustLieWithinTheMetricsToleranceOfEachOther(string metric, string first, string second, bool agree)
    {
        VerifierAgreement? agreement = Of(metric, first, second);

        (agreement is not null).ShouldBe(agree);
        Of(metric, second, first).ShouldBe(agreement, "the order of the reports does not matter");
    }

    [Theory]
    [InlineData(1, 2, 2)]
    [InlineData(2, 3, 2)]
    [InlineData(3, 4, 4)]
    [InlineData(-1, -2, -2)]
    [InlineData(-2, -3, -2)]
    [InlineData(long.MaxValue, long.MaxValue - 2, long.MaxValue - 1)]
    public void GivenAnOddSum_WhenHalved_ThenTheMidpointRoundsToEvenMicroUnits(long first, long second, long midpoint)
    {
        AttestationOptions wide = new() { PriceTolerance = 0.9m };

        VerifierAgreement.Of(Report(new MetricValue(first)), Report(new MetricValue(second)), Claim("price", ClaimTest.At), wide)
            .ShouldNotBeNull().Observed.ShouldBe(new MetricValue(midpoint));
    }

    [Fact]
    public void GivenOppositeVerdicts_WhenCompared_ThenTheyDisagreeHoweverCloseTheValues()
    {
        VerifierAgreement.Of(
            Report(MetricValue.FromDecimal(70.01m)), Report(MetricValue.FromDecimal(70m)) with { Stance = AttestationStance.Dispute }, Claim("price", ClaimTest.At), AttestationOptions.Default)
            .ShouldBeNull();
    }

    [Fact]
    public void GivenATouchClaim_WhenBothConfirm_ThenTheyAgreeWithoutAValueAndOnTheLaterObservation()
    {
        VerifierAgreement.Of(
            Report(MetricValue.FromDecimal(71m)) with { ObservedAt = By.AddDays(-1) }, Report(MetricValue.FromDecimal(95m)) with { ObservedAt = By.AddDays(-2) }, Claim("price", ClaimTest.Touch), AttestationOptions.Default)
            .ShouldBe(new VerifierAgreement(Verdict.Supported, null, By.AddDays(-1)));
    }

    // Only while the platform knows no currency for the claim can two be sent. A return has none, whatever its unit says.
    [Theory]
    [InlineData("price", ClaimTest.At, "EUR", false)]
    [InlineData("price", ClaimTest.Touch, "EUR", false)]
    [InlineData("revenue", ClaimTest.At, "EUR", false)]
    [InlineData("revenue", ClaimTest.At, "USD", true)]
    [InlineData("return", ClaimTest.At, null, true)]
    public void GivenEqualValuesInTheseUnits_WhenCompared_ThenTwoCurrenciesNeverAgree(string metric, ClaimTest test, string? unit, bool agree)
    {
        AttestedReport first = Report(MetricValue.FromDecimal(71m));

        (VerifierAgreement.Of(first, first with { Unit = unit }, Claim(metric, test), AttestationOptions.Default) is not null).ShouldBe(agree);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GivenAReportThatLostItsValueOrUnit_WhenCompared_ThenNothingIsSettled(bool value)
    {
        AttestedReport first = Report(MetricValue.FromDecimal(71m));
        AttestedReport damaged = value ? first with { Value = null } : first with { Unit = null };

        Should.Throw<InvalidDataException>(() => VerifierAgreement.Of(first, damaged, Claim("price", ClaimTest.At), AttestationOptions.Default));
    }

    private static VerifierAgreement? Of(string metric, string first, string second) =>
        VerifierAgreement.Of(Report(Number(first)), Report(Number(second)), Claim(metric, ClaimTest.At), AttestationOptions.Default);

    private static MetricValue Number(string text) => MetricValue.FromDecimal(decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture));

    private static AttestedReport Report(MetricValue value) =>
        new(AttestationStance.Confirm, value, null, By, "USD", null, AttestationSourceKind.Other, "a source", By);

    private static Claim Claim(string metric, ClaimTest test) =>
        new(TestHost.NewId(), ClaimKind.Claim, metric, ComparisonOp.Gt, MetricValue.FromDecimal(-1_000_000m), test, By, new Probability(6_000), null);
}
