// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Quorix.Api.Hosting;
using Quorix.Api.Registrations;
using Quorix.Application.Reads;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Tests;

/// <summary>The key search cursors are sealed under: shared by replicas, separate from the secret it comes from.</summary>
public sealed class SearchCursorKeyTests
{
    private static readonly string ChallengeKey = Convert.ToBase64String([.. Enumerable.Range(0, 32).Select(i => (byte)(i * 7))]);

    [Fact]
    public void GivenTwoReplicasWithTheSameChallengeKey_WhenEachDerivesTheCursorKey_ThenACursorOneSealsTheOtherOpens()
    {
        // Arrange
        CursorProtector first = new(ApplicationServicesRegistration.CursorKey(ChallengeKey, new Host(Environments.Production)));
        CursorProtector second = new(ApplicationServicesRegistration.CursorKey(ChallengeKey, new Host(Environments.Production)));
        byte[] bound = Encoding.UTF8.GetBytes("bound");

        // Act
        string sealedCursor = first.Seal("position"u8, bound);
        bool opened = second.TryOpen(sealedCursor, bound, out byte[] plaintext);

        // Assert
        opened.ShouldBeTrue();
        Encoding.UTF8.GetString(plaintext).ShouldBe("position");
    }

    [Fact]
    public void GivenTheChallengeKey_WhenTheCursorKeyIsDerived_ThenItIsNeitherTheSecretNorAnUnlabelledDerivation()
    {
        // Act
        byte[] key = ApplicationServicesRegistration.CursorKey(ChallengeKey, new Host(Environments.Production));
        byte[] unlabelled = HKDF.DeriveKey(HashAlgorithmName.SHA256, Convert.FromBase64String(ChallengeKey), CursorProtector.KeyLength);

        // Assert
        key.ShouldNotBe(Convert.FromBase64String(ChallengeKey));
        key.ShouldNotBe(unlabelled);
    }

    [Fact]
    public void GivenNoChallengeKey_WhenTheCursorKeyIsNeededOutsideDevelopment_ThenTheServiceIsNotConfigured()
    {
        // Act / Assert
        Should.Throw<ServiceNotConfiguredException>(() => ApplicationServicesRegistration.CursorKey(null, new Host(Environments.Production)));
        ApplicationServicesRegistration.CursorKey(null, new Host(Environments.Development)).Length.ShouldBe(CursorProtector.KeyLength);
    }

    [Fact]
    public void GivenASealedCursor_WhenOpenedWithOtherAssociatedDataOrAlteredOrUnderAnotherKey_ThenItDoesNotOpen()
    {
        // Arrange
        CursorProtector protector = new(ApplicationServicesRegistration.CursorKey(ChallengeKey, new Host(Environments.Production)));
        CursorProtector other = new(RandomNumberGenerator.GetBytes(CursorProtector.KeyLength));
        string agent = QxId.Create(DateTimeOffset.UnixEpoch, 1, 1).ToString();
        string sealedCursor = protector.Seal("position"u8, Encoding.UTF8.GetBytes(agent));
        char[] altered = sealedCursor.ToCharArray();
        altered[^3] = altered[^3] == 'A' ? 'B' : 'A';

        // Act / Assert
        protector.TryOpen(sealedCursor, "someone else"u8, out _).ShouldBeFalse();
        protector.TryOpen(new string(altered), Encoding.UTF8.GetBytes(agent), out _).ShouldBeFalse();
        other.TryOpen(sealedCursor, Encoding.UTF8.GetBytes(agent), out _).ShouldBeFalse();
        protector.TryOpen("!!", Encoding.UTF8.GetBytes(agent), out _).ShouldBeFalse();
        protector.TryOpen(sealedCursor, Encoding.UTF8.GetBytes(agent), out _).ShouldBeTrue();
    }

    private sealed class Host(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Quorix.Api";

        public string ContentRootPath { get; set; } = "/";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
