// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Quorix.Api.Abuse;
using Quorix.Api.Configuration;
using Quorix.DataLayer.InMemory;
using Quorix.DataLayer.InMemory.Stores;

namespace Quorix.Api.Tests;

public sealed class RegistrationChallengeTests
{
    private const string Base64UrlAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(1, 1)]
    [InlineData(1, 8)]
    public async Task GivenARedeemedChallenge_WhenAPartIsRespelledInItsUnusedLowBits_ThenTheRespellingIsRefused(int part, int flip)
    {
        // Arrange: the 25-byte payload (part 1) ends in a character with four unused bits, the 32-byte MAC
        // (part 2) in one with two. The strict decoder refuses either respelling, so the challenge text
        // that keys the single-use marker has one spelling.
        RegistrationChallenges challenges = Create();
        string issued = challenges.Issue().Challenge;
        string[] parts = issued.Split('.');
        string last = parts[part];
        parts[part] = last[..^1] + Base64UrlAlphabet[Base64UrlAlphabet.IndexOf(last[^1], StringComparison.Ordinal) ^ flip];
        string respelled = string.Join('.', parts);
        (await challenges.RedeemAsync(issued, Solve(issued, 4), Ct)).ShouldBeNull();

        // Act
        string? again = await challenges.RedeemAsync(respelled, Solve(respelled, 4), Ct);

        // Assert
        again.ShouldBe("The challenge was not issued by this server.");
    }

    private static RegistrationChallenges Create() => new(
        Options.Create(new AbuseOptions { Registration = new RegistrationChallengeOptions { ChallengeKey = Convert.ToBase64String(new byte[32]), Difficulty = 4 } }),
        new ProductionEnvironment(),
        new InMemoryUseOnceStore(new InMemoryDatabase()),
        new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)));

    private static string Solve(string challenge, int difficulty)
    {
        for (int i = 0; ; i++)
        {
            string solution = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (RegistrationChallenges.LeadingZeroBits(SHA256.HashData(Encoding.ASCII.GetBytes(challenge + ":" + solution))) >= difficulty)
            {
                return solution;
            }
        }
    }

    private sealed class ProductionEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;

        public string ApplicationName { get; set; } = "Quorix.Api";

        public string ContentRootPath { get; set; } = "/";

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
