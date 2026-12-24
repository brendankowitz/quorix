// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Configuration;

namespace Quorix.Application.Tests.Verifiers;

public sealed class VerifierOptionsTests
{
    [Fact]
    public void GivenNoSettings_WhenRead_ThenTheAmendmentsDefaultsApply()
    {
        VerifierOptions options = VerifierOptions.Read(_ => null);

        options.ShouldBe(VerifierOptions.Default);
        (options.FallbackDays, options.ReportHours, options.MaxOpenTasks, options.OwnerIndependenceDays, options.PauseWindowScored, options.PauseMinAccuracy, options.PauseNoShowLimit, options.PauseNoShowDays)
            .ShouldBe((14, 72, 20, 90, 50, 0.9m, 3, 30));
    }

    [Fact]
    public void GivenEverySetting_WhenRead_ThenEachIsTakenFromItsOwnKey()
    {
        Dictionary<string, string> settings = new()
        {
            ["Verification:Resolution:VerifierFallbackDays"] = "1",
            ["Verification:TrustedVerifiers:ReportHours"] = "2",
            ["Verification:TrustedVerifiers:MaxOpenTasks"] = "3",
            ["Verification:TrustedVerifiers:OwnerIndependenceDays"] = "4",
            ["Verification:TrustedVerifiers:Pause:WindowScored"] = "5",
            ["Verification:TrustedVerifiers:Pause:MinAccuracy"] = "0.6",
            ["Verification:TrustedVerifiers:Pause:NoShowLimit"] = "0",
            ["Verification:TrustedVerifiers:Pause:NoShowDays"] = "8",
        };

        VerifierOptions.Read(settings.GetValueOrDefault).ShouldBe(new VerifierOptions
        {
            FallbackDays = 1,
            ReportHours = 2,
            MaxOpenTasks = 3,
            OwnerIndependenceDays = 4,
            PauseWindowScored = 5,
            PauseMinAccuracy = 0.6m,
            PauseNoShowLimit = 0,
            PauseNoShowDays = 8,
        });
    }

    [Theory]
    [InlineData("Verification:Resolution:VerifierFallbackDays", "0")]
    [InlineData("Verification:TrustedVerifiers:ReportHours", "-1")]
    [InlineData("Verification:TrustedVerifiers:Pause:MinAccuracy", "1.1")]
    [InlineData("Verification:TrustedVerifiers:Pause:NoShowLimit", "three")]
    public void GivenASettingThatMakesNoSense_WhenRead_ThenTheHostFailsToStart(string key, string value) =>
        Should.Throw<Exception>(() => VerifierOptions.Read(k => k == key ? value : null)).ShouldBeAssignableTo<SystemException>();
}
