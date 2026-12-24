// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Quorix.Application.Features.Jobs;
using Quorix.Workers.Registrations;

namespace Quorix.Workers.Tests.Registrations;

public sealed partial class RebuildLeaseTimeoutTests
{
    [Fact]
    public void GivenTheDeployedAggregatesRebuildJob_WhenItsLeaseIsConfigured_ThenTheLeaseOutlivesTheJobsReplicaTimeout()
    {
        // Arrange: the timeout infra/main.bicep gives the job, and the setting it passes the job from the same value.
        string bicep = File.ReadAllText(Path.Combine(RepositoryRoot(), "infra", "main.bicep"));
        int timeoutSeconds = int.Parse(TimeoutVariable().Match(bicep).Groups[1].Value, CultureInfo.InvariantCulture);
        string job = bicep[bicep.IndexOf("name: '${name}-aggregates-rebuild'", StringComparison.Ordinal)..];
        job = job[..job.IndexOf("\nresource ", StringComparison.Ordinal)];
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AggregatesRebuild:TimeoutSeconds"] = timeoutSeconds.ToString(CultureInfo.InvariantCulture) })
            .Build();

        // Act
        RebuildLimits configured = ApplicationServicesRegistration.RebuildLimitsFrom(configuration);
        RebuildLimits unconfigured = ApplicationServicesRegistration.RebuildLimitsFrom(new ConfigurationBuilder().Build());

        // Assert
        job.ShouldContain("replicaTimeout: aggregatesRebuildTimeoutSeconds", Case.Sensitive, "the job's timeout is the shared value");
        job.ShouldContain("name: 'AggregatesRebuild__TimeoutSeconds'", Case.Sensitive, "and the job is told it");
        job.ShouldContain("value: string(aggregatesRebuildTimeoutSeconds)", Case.Sensitive);
        configured.JobTimeout.ShouldBe(TimeSpan.FromSeconds(timeoutSeconds));
        configured.LeaseDuration.ShouldBeGreaterThan(TimeSpan.FromSeconds(timeoutSeconds), "a lease is taken over only once the execution holding it was stopped");
        unconfigured.LeaseDuration.ShouldBeGreaterThan(TimeSpan.FromSeconds(timeoutSeconds), "the default matches what is deployed");
    }

    [Fact]
    public void GivenTheDeployedResolveClaimsJob_WhenItsLeaseIsConfigured_ThenTheSharedMaintenanceLeaseOutlivesTheJobsReplicaTimeout()
    {
        // Arrange: the resolve-claims job holds the rebuild's lease, so it too must keep it until the platform stops it.
        string bicep = File.ReadAllText(Path.Combine(RepositoryRoot(), "infra", "main.bicep"));
        int timeoutSeconds = int.Parse(ResolveTimeoutVariable().Match(bicep).Groups[1].Value, CultureInfo.InvariantCulture);
        string job = bicep[bicep.IndexOf("name: 'resolve-claims'", StringComparison.Ordinal)..];
        job = job[..job.IndexOf('}', StringComparison.Ordinal)];
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Verification:Resolution:TimeoutSeconds"] = timeoutSeconds.ToString(CultureInfo.InvariantCulture) })
            .Build();

        // Act
        Application.Configuration.ResolutionOptions configured = ApplicationServicesRegistration.ResolutionOptionsFrom(configuration);
        Application.Configuration.ResolutionOptions unconfigured = ApplicationServicesRegistration.ResolutionOptionsFrom(new ConfigurationBuilder().Build());

        // Assert
        job.ShouldContain("timeoutSeconds: resolveClaimsTimeoutSeconds", Case.Sensitive, "the job's timeout is the shared value");
        bicep.ShouldContain("name: 'Verification__Resolution__TimeoutSeconds'", Case.Sensitive, "and the workers are told it");
        bicep.ShouldContain("value: string(resolveClaimsTimeoutSeconds)", Case.Sensitive);
        configured.LeaseDuration.ShouldBeGreaterThan(TimeSpan.FromSeconds(timeoutSeconds));
        unconfigured.LeaseDuration.ShouldBeGreaterThan(TimeSpan.FromSeconds(timeoutSeconds), "the default matches what is deployed");
    }

    [Fact]
    public void GivenTheDeployedVerifyClaimsJob_WhenItsTimeoutIsRead_ThenItLeavesTheLastPageTimeAndEndsBeforeTheLease()
    {
        // Arrange: this job's timeout is a literal beside its schedule.
        string bicep = File.ReadAllText(Path.Combine(RepositoryRoot(), "infra", "main.bicep"));
        string job = bicep[bicep.IndexOf("name: 'verify-claims'", StringComparison.Ordinal)..];

        // Act
        TimeSpan timeout = TimeSpan.FromSeconds(int.Parse(JobTimeout().Match(job[..job.IndexOf('}', StringComparison.Ordinal)]).Groups[1].Value, CultureInfo.InvariantCulture));

        // Assert
        timeout.ShouldBeGreaterThan(VerifyClaimsHandler.WorkTime, "the page a run is on when its work time ends can finish");
        timeout.ShouldBeLessThan(VerifyClaimsHandler.LeaseDuration, "a lease is taken over only once the execution holding it was stopped");
    }

    [Fact]
    public void GivenANonPositiveTimeout_WhenTheLeaseIsConfigured_ThenTheHostRefusesIt() =>
        Should.Throw<InvalidOperationException>(() => ApplicationServicesRegistration.RebuildLimitsFrom(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["AggregatesRebuild:TimeoutSeconds"] = "0" }).Build()));

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Quorix.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (Quorix.slnx) was not found above the test's directory.");
    }

    [GeneratedRegex(@"^var aggregatesRebuildTimeoutSeconds = (\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex TimeoutVariable();

    [GeneratedRegex(@"^\s*timeoutSeconds: (\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex JobTimeout();

    [GeneratedRegex(@"^var resolveClaimsTimeoutSeconds = (\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex ResolveTimeoutVariable();
}
