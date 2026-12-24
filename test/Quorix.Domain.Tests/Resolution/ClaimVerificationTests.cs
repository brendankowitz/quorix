// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Resolution;

namespace Quorix.Domain.Tests.Resolution;

/// <summary>Amendment A1, sections 3 and 8: verification levels and which of them are scored.</summary>
public sealed class ClaimVerificationTests
{
    private static readonly DateTimeOffset ObservedAt = new(2025, 12, 31, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void GivenAResolverResult_WhenBuilt_ThenItIsOfficialScoredAndKeepsItsSource()
    {
        // Act
        ClaimVerification verification = ClaimVerification.ByResolver("sec-edgar", "EDGAR 0001628280-26-010047", ObservedAt);

        // Assert
        verification.Level.ShouldBe(VerificationLevel.Official);
        verification.Method.ShouldBe(VerificationMethod.Resolver);
        verification.Attribution.ShouldBe("sec-edgar");
        verification.SourceRef.ShouldBe("EDGAR 0001628280-26-010047");
        verification.ObservedAt.ShouldBe(ObservedAt);
        verification.IsScored.ShouldBeTrue();
    }

    [Fact]
    public void GivenNoVerification_WhenAsked_ThenItIsUnverifiedAndNotScored()
    {
        ClaimVerification.Unverified.Level.ShouldBe(VerificationLevel.Unverified);
        ClaimVerification.Unverified.Method.ShouldBe(VerificationMethod.None);
        ClaimVerification.Unverified.IsScored.ShouldBeFalse();
    }

    [Theory]
    [InlineData("", "ref")]
    [InlineData(" ", "ref")]
    [InlineData("sec-edgar", "")]
    public void GivenAnEmptyAttributionOrReference_WhenAResolverResultIsBuilt_ThenItIsRefused(string attribution, string sourceRef)
    {
        Should.Throw<ArgumentException>(() => ClaimVerification.ByResolver(attribution, sourceRef, ObservedAt));
    }

    [Fact]
    public void GivenAReferenceLongerThanTheLimit_WhenAResolverResultIsBuilt_ThenItIsRefused()
    {
        string atLimit = new('r', ClaimVerification.MaxSourceRefLength);

        ClaimVerification.ByResolver("ecb-fx", atLimit, ObservedAt).SourceRef.ShouldBe(atLimit);
        Should.Throw<ArgumentException>(() => ClaimVerification.ByResolver("ecb-fx", atLimit + "r", ObservedAt));
    }

    [Fact]
    public void GivenStoredValues_WhenRestored_ThenTheFactoriesRulesApply()
    {
        // Act
        ClaimVerification official = ClaimVerification.Restore(VerificationLevel.Official, VerificationMethod.Resolver, "ecb-fx", "ECB EXR D.USD.EUR.SP00.A 2026-03-13", ObservedAt);
        ClaimVerification unverified = ClaimVerification.Restore(VerificationLevel.Unverified, VerificationMethod.None, null, null, null);

        // Assert
        official.ShouldBe(ClaimVerification.ByResolver("ecb-fx", "ECB EXR D.USD.EUR.SP00.A 2026-03-13", ObservedAt));
        unverified.ShouldBeSameAs(ClaimVerification.Unverified);
    }

    [Theory]
    [InlineData(VerificationLevel.Official, VerificationMethod.Jury)]
    [InlineData(VerificationLevel.Verified, VerificationMethod.TrustedVerifier)]
    [InlineData(VerificationLevel.Verified, VerificationMethod.Resolver)]
    [InlineData(VerificationLevel.Peer, VerificationMethod.Attestation)]
    [InlineData(VerificationLevel.Official, VerificationMethod.None)]
    [InlineData(VerificationLevel.Unverified, VerificationMethod.Resolver)]
    public void GivenACombinationNotRecordedYet_WhenRestored_ThenItIsRefused(VerificationLevel level, VerificationMethod method)
    {
        Should.Throw<ArgumentException>(() => ClaimVerification.Restore(level, method, "sec-edgar", "ref", ObservedAt));
    }

    [Fact]
    public void GivenTwoVerifiersAgreed_WhenStoredAndRestored_ThenItIsVerifiedScoredAndNamesNoSource()
    {
        // Act
        ClaimVerification verified = ClaimVerification.ByTrustedVerifiers(ObservedAt);

        // Assert
        (verified.Level, verified.Method, verified.Attribution, verified.SourceRef, verified.ObservedAt)
            .ShouldBe((VerificationLevel.Verified, VerificationMethod.TrustedVerifier, null, null, ObservedAt));
        verified.IsScored.ShouldBeTrue();
        ClaimVerification.Restore(VerificationLevel.Verified, VerificationMethod.TrustedVerifier, null, null, ObservedAt).ShouldBe(verified);
        Should.Throw<ArgumentException>(() => ClaimVerification.Restore(VerificationLevel.Verified, VerificationMethod.TrustedVerifier, null, null, null));
    }

    [Fact]
    public void GivenAnOfficialRowMissingItsSource_WhenRestored_ThenItIsRefused()
    {
        Should.Throw<ArgumentException>(() => ClaimVerification.Restore(VerificationLevel.Official, VerificationMethod.Resolver, null, "ref", ObservedAt));
        Should.Throw<ArgumentException>(() => ClaimVerification.Restore(VerificationLevel.Unverified, VerificationMethod.None, "sec-edgar", null, null));
    }
}
