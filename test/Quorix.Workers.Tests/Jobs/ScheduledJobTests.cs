// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.RegularExpressions;
using Quorix.Workers.Jobs;

namespace Quorix.Workers.Tests.Jobs;

/// <summary>The schedule in infra/main.bicep against the jobs this image knows and the deployment's image check.</summary>
public sealed partial class ScheduledJobTests
{
    [Fact]
    public void GivenTheDeployedSchedule_WhenItsJobsAreCompared_ThenEachIsAKnownJobAndItsImageIsCheckedAfterADeploy()
    {
        // Arrange
        string root = RepositoryRoot();
        string bicep = File.ReadAllText(Path.Combine(root, "infra", "main.bicep"));
        string schedule = bicep[bicep.IndexOf("var scheduledJobs = [", StringComparison.Ordinal)..];
        schedule = schedule[..schedule.IndexOf("\n]", StringComparison.Ordinal)];
        string deploy = File.ReadAllText(Path.Combine(root, ".github", "workflows", "deploy.yml"));

        // Act
        string[] scheduled = [.. JobName().Matches(schedule).Select(m => m.Groups[1].Value)];
        string[] verified = CheckedJobs().Match(deploy).Groups[1].Value.Split(' ');

        // Assert
        scheduled.ShouldContain(WorkerJobs.Leaderboards);
        scheduled.ShouldBeSubsetOf(WorkerJobs.Names);
        scheduled.ShouldBeSubsetOf(verified);
    }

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

    [GeneratedRegex(@"^\s+name: '([a-z-]+)'\s*$", RegexOptions.Multiline)]
    private static partial Regex JobName();

    [GeneratedRegex(@"for job in ([a-z -]+); do")]
    private static partial Regex CheckedJobs();
}
