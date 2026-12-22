// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Configuration;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Tests.Attestations;

public sealed class AttestationOptionsTests
{
    [Fact]
    public void GivenNoSettings_WhenRead_ThenTheAmendmentsDefaultsApply()
    {
        AttestationOptions options = AttestationOptions.Read(_ => null);

        options.ShouldBe(AttestationOptions.Default);
        (options.MinTier, options.WindowDays, options.PriceTolerance, options.FundamentalsTolerance, options.FundamentalsMinUnits, options.FundamentalsMinPerShare, options.MinScoredForDisplay)
            .ShouldBe((TrustTier.Active, 90, 0.005m, 0.001m, 1m, 0.01m, 10));
    }

    [Fact]
    public void GivenEverySetting_WhenRead_ThenEachIsTakenFromItsOwnKey()
    {
        Dictionary<string, string> settings = new()
        {
            ["Verification:Attest:MinTier"] = "Trusted",
            ["Verification:Attest:WindowDays"] = "30",
            ["Verification:Tolerance:PricePct"] = "0.01",
            ["Verification:Tolerance:FundamentalsPct"] = "0.002",
            ["Verification:Tolerance:FundamentalsMinUnits"] = "5",
            ["Verification:Tolerance:FundamentalsMinPerShare"] = "0.02",
            ["Verification:Accuracy:MinScoredForDisplay"] = "20",
        };

        AttestationOptions options = AttestationOptions.Read(settings.GetValueOrDefault);

        options.ShouldBe(new AttestationOptions { MinTier = TrustTier.Trusted, WindowDays = 30, PriceTolerance = 0.01m, FundamentalsTolerance = 0.002m, FundamentalsMinUnits = 5, FundamentalsMinPerShare = 0.02m, MinScoredForDisplay = 20 });
    }

    [Theory]
    [InlineData("Verification:Attest:MinTier", "Probation")]
    [InlineData("Verification:Attest:MinTier", "everyone")]
    [InlineData("Verification:Attest:WindowDays", "0")]
    [InlineData("Verification:Attest:WindowDays", "-1")]
    [InlineData("Verification:Tolerance:PricePct", "1")]
    [InlineData("Verification:Tolerance:FundamentalsMinPerShare", "-0.01")]
    [InlineData("Verification:Accuracy:MinScoredForDisplay", "ten")]
    public void GivenASettingThatMakesNoSense_WhenRead_ThenTheHostFailsToStart(string key, string value) =>
        Should.Throw<Exception>(() => AttestationOptions.Read(k => k == key ? value : null)).ShouldBeAssignableTo<SystemException>();
}
