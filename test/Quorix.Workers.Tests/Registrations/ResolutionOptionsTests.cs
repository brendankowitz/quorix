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
                ["Verification:Resolution:IssuerBindDays"] = "3",
                ["Verification:Resolution:TimeoutSeconds"] = "600",
            })
            .Build();

        // Act
        ResolutionOptions options = ApplicationServicesRegistration.ResolutionOptionsFrom(configuration);

        // Assert
        (options.LookbackDays, options.LateCheckDays, options.WindowDays, options.IssuerBindDays).ShouldBe((60, 30, 14, 3));
        options.JobTimeout.ShouldBe(TimeSpan.FromSeconds(600));
        options.LeaseDuration.ShouldBe(TimeSpan.FromMinutes(15), "the job's timeout and the rebuild lease's margin");
    }

    [Fact]
    public void GivenNoTimeout_WhenRead_ThenTheLeaseOutlastsTheDeployedJobTimeout()
    {
        ResolutionOptions options = ApplicationServicesRegistration.ResolutionOptionsFrom(new ConfigurationBuilder().Build());

        options.LeaseDuration.ShouldBe(TimeSpan.FromSeconds(1800) + TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    public void GivenANonPositiveTimeout_WhenRead_ThenTheHostRefusesIt(string seconds)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Verification:Resolution:TimeoutSeconds"] = seconds })
            .Build();

        Should.Throw<InvalidOperationException>(() => ApplicationServicesRegistration.ResolutionOptionsFrom(configuration));
    }

    [Theory]
    [InlineData("Verification:Resolution:LookbackDays")]
    [InlineData("Verification:Resolution:LateCheckDays")]
    [InlineData("Verification:Attest:WindowDays")]
    [InlineData("Verification:Resolution:IssuerBindDays")]
    public void GivenANonPositiveWindow_WhenRead_ThenTheHostRefusesIt(string key)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key] = "0" })
            .Build();

        Should.Throw<ArgumentOutOfRangeException>(() => ApplicationServicesRegistration.ResolutionOptionsFrom(configuration));
    }
}
