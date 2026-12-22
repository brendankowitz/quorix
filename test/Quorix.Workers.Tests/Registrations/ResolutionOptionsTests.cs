// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Configuration;
using Quorix.Application.Configuration;
using Quorix.Workers.Registrations;

namespace Quorix.Workers.Tests.Registrations;

public sealed class ResolutionOptionsTests
{
    [Fact]
    public void GivenNoSettings_WhenTheResolutionWindowsAreRead_ThenAmendmentA1sDefaultsApply()
    {
        ResolutionOptions options = ApplicationServicesRegistration.ResolutionOptionsFrom(new ConfigurationBuilder().Build());

        options.ShouldBe(ResolutionOptions.Default);
        (options.LateCheckDays, options.WindowDays).ShouldBe((365, 90));
    }

    [Fact]
    public void GivenSettings_WhenTheResolutionWindowsAreRead_ThenEachIsApplied()
    {
        // Arrange
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Verification:Resolution:LookbackDays"] = "60",
                ["Verification:Resolution:LateCheckDays"] = "30",
                ["Verification:Attest:WindowDays"] = "14",
            })
            .Build();

        // Act
        ResolutionOptions options = ApplicationServicesRegistration.ResolutionOptionsFrom(configuration);

        // Assert
        (options.LookbackDays, options.LateCheckDays, options.WindowDays).ShouldBe((60, 30, 14));
    }

    [Fact]
    public void GivenANonPositiveWindow_WhenRead_ThenTheHostRefusesIt()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Verification:Attest:WindowDays"] = "0" })
            .Build();

        Should.Throw<ArgumentOutOfRangeException>(() => ApplicationServicesRegistration.ResolutionOptionsFrom(configuration));
    }
}
