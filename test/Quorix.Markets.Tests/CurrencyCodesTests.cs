// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets.Tests;

/// <summary>Which currency codes an instrument can be quoted in.</summary>
public sealed class CurrencyCodesTests
{
    [Theory]
    [InlineData("AUD")]
    [InlineData("XOF")]
    [InlineData("XAF")]
    [InlineData("XCD")]
    [InlineData("XPF")]
    [InlineData("ZWG")]
    public void GivenMoneyInCirculation_WhenChecked_ThenItIsCurrent(string code) => CurrencyCodes.IsCurrent(code).ShouldBeTrue();

    [Theory]
    [InlineData("ZZZ")] // never assigned
    [InlineData("XXX")] // no currency
    [InlineData("XTS")] // testing
    [InlineData("XAU")]
    [InlineData("XAG")]
    [InlineData("XPT")]
    [InlineData("XPD")]
    [InlineData("XDR")]
    [InlineData("CLF")]
    [InlineData("USN")]
    [InlineData("CHE")]
    [InlineData("DEM")] // withdrawn
    [InlineData("HRK")]
    [InlineData("GBX")] // a quoting unit, not a code
    [InlineData("aud")]
    [InlineData("")]
    [InlineData(null)]
    public void GivenAnythingElse_WhenChecked_ThenItIsNot(string? code) => CurrencyCodes.IsCurrent(code).ShouldBeFalse();
}
