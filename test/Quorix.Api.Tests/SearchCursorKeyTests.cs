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

/// <summary>The keys search cursors are sealed and validated under: shared by replicas, separate from the secret they come from.</summary>
public sealed class SearchCursorKeyTests
{
    private static readonly string ChallengeKey = Convert.ToBase64String([.. Enumerable.Range(0, 32).Select(i => (byte)(i * 7))]);

    [Fact]
    public void GivenTwoReplicasWithTheSameChallengeKey_WhenEachDerivesTheCursorKey_ThenACursorOneSealsTheOtherOpens()
    {
        // Arrange
        CursorProtector first = ApplicationServicesRegistration.CursorProtector(ChallengeKey, new Host(Environments.Production));
        CursorProtector second = ApplicationServicesRegistration.CursorProtector(ChallengeKey, new Host(Environments.Production));
        byte[] bound = Encoding.UTF8.GetBytes("bound");

        // Act
        string sealedCursor = first.Seal("position"u8, bound);
        CursorOpening opened = second.TryOpen(sealedCursor, bound, out byte[] plaintext);

        // Assert
        opened.ShouldBe(CursorOpening.Opened);
        Encoding.UTF8.GetString(plaintext).ShouldBe("position");
        second.Validator("position"u8, bound).ShouldBe(first.Validator("position"u8, bound));
    }

    [Fact]
    public void GivenTheChallengeKey_WhenTheCursorKeysAreDerived_ThenEachIsLabelledAndTheyDiffer()
    {
        // Act
        byte[] seal = ApplicationServicesRegistration.DerivedKey(ChallengeKey, new Host(Environments.Production), ApplicationServicesRegistration.CursorKeyPurpose);
        byte[] validator = ApplicationServicesRegistration.DerivedKey(ChallengeKey, new Host(Environments.Production), ApplicationServicesRegistration.CursorValidatorKeyPurpose);
        byte[] unlabelled = HKDF.DeriveKey(HashAlgorithmName.SHA256, Convert.FromBase64String(ChallengeKey), CursorProtector.KeyLength);

        // Assert
        seal.ShouldNotBe(Convert.FromBase64String(ChallengeKey));
        seal.ShouldNotBe(unlabelled);
        validator.ShouldNotBe(unlabelled);
        validator.ShouldNotBe(seal);
    }

    [Fact]
    public void GivenNoChallengeKey_WhenTheCursorKeyIsNeededOutsideDevelopment_ThenTheServiceIsNotConfigured()
    {
        // Act / Assert
        Should.Throw<ServiceNotConfiguredException>(() => ApplicationServicesRegistration.CursorProtector(null, new Host(Environments.Production)));
        ApplicationServicesRegistration.CursorProtector(null, new Host(Environments.Development)).ShouldNotBeNull();
    }

    [Fact]
    public void GivenASealedCursor_WhenOpenedWithOtherAssociatedDataOrAlteredOrUnderAnotherKey_ThenItIsNotAuthenticAndAnotherShapeIsMalformed()
    {
        // Arrange
        CursorProtector protector = ApplicationServicesRegistration.CursorProtector(ChallengeKey, new Host(Environments.Production));
        CursorProtector other = new(RandomNumberGenerator.GetBytes(CursorProtector.KeyLength), RandomNumberGenerator.GetBytes(CursorProtector.KeyLength));
        string agent = QxId.Create(DateTimeOffset.UnixEpoch, 1, 1).ToString();
        string sealedCursor = protector.Seal("position"u8, Encoding.UTF8.GetBytes(agent));
        char[] altered = sealedCursor.ToCharArray();
        altered[^3] = altered[^3] == 'A' ? 'B' : 'A';

        // Act / Assert
        protector.TryOpen(sealedCursor, "someone else"u8, out _).ShouldBe(CursorOpening.NotAuthentic);
        protector.TryOpen(new string(altered), Encoding.UTF8.GetBytes(agent), out _).ShouldBe(CursorOpening.NotAuthentic);
        other.TryOpen(sealedCursor, Encoding.UTF8.GetBytes(agent), out _).ShouldBe(CursorOpening.NotAuthentic);
        protector.TryOpen("!!", Encoding.UTF8.GetBytes(agent), out _).ShouldBe(CursorOpening.Malformed);
        protector.TryOpen("AQID", Encoding.UTF8.GetBytes(agent), out _).ShouldBe(CursorOpening.Malformed);
        protector.TryOpen(sealedCursor, Encoding.UTF8.GetBytes(agent), out _).ShouldBe(CursorOpening.Opened);
        protector.Validator("position"u8, Encoding.UTF8.GetBytes(agent)).ShouldNotBe(other.Validator("position"u8, Encoding.UTF8.GetBytes(agent)));
        protector.Validator("position"u8, Encoding.UTF8.GetBytes(agent)).ShouldNotBe(protector.Validator("position2"u8, Encoding.UTF8.GetBytes(agent)));
    }

    private sealed class Host(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Quorix.Api";

        public string ContentRootPath { get; set; } = "/";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
