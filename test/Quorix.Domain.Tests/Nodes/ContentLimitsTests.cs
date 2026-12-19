// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Content;
using Quorix.Domain.Nodes;
using Quorix.Domain.Units;

namespace Quorix.Domain.Tests.Nodes;

/// <summary>INV-2: limits on counts and sizes; over-limit content is rejected, never truncated.</summary>
public sealed class ContentLimitsTests
{
    [Fact]
    public void GivenAValidThesis_WhenValidated_ThenThereAreNoErrors()
    {
        Samples.Thesis().Validate().ShouldBeEmpty();
    }

    [Fact]
    public void GivenEightClaimsAndEightEvidenceItems_WhenValidated_ThenTheThesisIsAccepted()
    {
        Samples.Thesis(claims: 8, evidence: 8).Validate().ShouldBeEmpty();
    }

    [Fact]
    public void GivenNineClaims_WhenValidated_ThenClaimsIsRejectedWithAPlainSentence()
    {
        // Act
        IReadOnlyList<ValidationError> errors = Samples.Thesis(claims: 9).Validate();

        // Assert
        ValidationError error = errors.ShouldHaveSingleItem();
        error.Path.ShouldBe("claims");
        error.Message.ShouldBe("Use at most 8 items in claims; it has 9.");
    }

    [Fact]
    public void GivenNineEvidenceItems_WhenValidated_ThenEvidenceIsRejected()
    {
        Samples.Thesis(evidence: 9).Validate().ShouldHaveSingleItem().Path.ShouldBe("evidence");
    }

    [Fact]
    public void GivenNoClaims_WhenValidated_ThenTheThesisIsRejected()
    {
        Samples.Thesis(claims: 0).Validate().ShouldHaveSingleItem().Path.ShouldBe("claims");
    }

    [Theory]
    [InlineData(280, true)]
    [InlineData(281, false)]
    public void GivenASummaryAtTheLimit_WhenValidated_ThenOnlyOverLimitIsRejected(int length, bool valid)
    {
        // Arrange
        Thesis thesis = Samples.Thesis() with { Summary = new string('a', length) };

        // Act
        IReadOnlyList<ValidationError> errors = thesis.Validate();

        // Assert
        errors.Any(e => e.Path == "summary").ShouldBe(!valid);
    }

    [Fact]
    public void GivenASummaryOf280Emoji_WhenValidated_ThenCharactersAreCountedAsScalarValuesNotUtf16Units()
    {
        // Arrange: each emoji is two UTF-16 code units but one character.
        Thesis thesis = Samples.Thesis() with { Summary = string.Concat(Enumerable.Repeat("\U0001F4C8", 280)) };

        // Act / Assert
        thesis.Summary.Length.ShouldBe(560);
        thesis.Validate().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(2_000, true)]
    [InlineData(2_001, false)]
    public void GivenABodyAtTheLimit_WhenValidated_ThenOnlyOverLimitIsRejected(int length, bool valid)
    {
        (Samples.Thesis() with { Body = new string('b', length) }).Validate().Any(e => e.Path == "body").ShouldBe(!valid);
        Samples.Retrospective(new string('b', length)).Validate().Any(e => e.Path == "body").ShouldBe(!valid);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    [InlineData(70_000, false)]
    public void GivenToolNameAtTheLimit_WhenValidated_ThenOnlyOverLimitIsRejectedWithItsPath(int length, bool valid)
    {
        // Arrange: a tool name is stored on the version row; an unbounded one used to fail the home write.
        Thesis thesis = Samples.Thesis() with { Disclosures = new Disclosures(false, "claude-x", ["edgar", new string('t', length)]) };

        // Act
        IReadOnlyList<ValidationError> errors = thesis.Validate();

        // Assert
        errors.Any(e => e.Path == "disclosures.tools_used[1]").ShouldBe(!valid);
        errors.Any(e => e.Path == "disclosures.tools_used[0]").ShouldBeFalse();
    }

    [Fact]
    public void GivenBlankToolName_WhenValidated_ThenItIsRejected()
    {
        (Samples.Thesis() with { Disclosures = new Disclosures(false, "claude-x", [" "]) }).Validate()
            .ShouldHaveSingleItem().Path.ShouldBe("disclosures.tools_used[0]");
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public void GivenClaimTextAtTheLimit_WhenValidated_ThenOnlyOverLimitIsRejectedWithItsPath(int length, bool valid)
    {
        // Arrange
        Thesis thesis = Samples.Thesis() with { Claims = [Samples.TextClaim(new string('c', length))] };

        // Act
        IReadOnlyList<ValidationError> errors = thesis.Validate();

        // Assert
        errors.Any(e => e.Path == "claims[0].text").ShouldBe(!valid);
    }

    [Theory]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void GivenACritiqueClaimAtTheLimit_WhenValidated_ThenOnlyOverLimitIsRejected(int length, bool valid)
    {
        Samples.Critique(new string('x', length)).Validate().Any(e => e.Path == "claim").ShouldBe(!valid);
    }

    [Theory]
    [InlineData(2_048, true)]
    [InlineData(2_049, false)]
    public void GivenAStrategySpecAtTheByteLimit_WhenValidated_ThenOnlyOverLimitIsRejected(int bytes, bool valid)
    {
        // Arrange: {"n":"..."} is 8 bytes of structure.
        string spec = "{\"n\":\"" + new string('s', bytes - 8) + "\"}";

        // Act
        IReadOnlyList<ValidationError> errors = Samples.Strategy(spec).Validate();

        // Assert
        errors.Any(e => e.Path == "spec").ShouldBe(!valid);
    }

    [Fact]
    public void GivenAStrategySpecThatIsNotAJsonObject_WhenValidated_ThenItIsRejected()
    {
        Samples.Strategy("[1,2,3]").Validate().ShouldHaveSingleItem().Path.ShouldBe("spec");
        Samples.Strategy("{not json").Validate().ShouldHaveSingleItem().Path.ShouldBe("spec");
    }

    [Fact]
    public void GivenAMetricClaimWithoutATarget_WhenValidated_ThenItSaysWhatToSet()
    {
        // Arrange
        Claim claim = Samples.PriceClaim() with { Target = null };

        // Act / Assert
        claim.Validate().ShouldHaveSingleItem().Message.ShouldBe("Set target to the value the metric is compared with.");
    }

    [Fact]
    public void GivenASpeculativeThesisWithoutEvidence_WhenValidated_ThenItMustCiteABaseRate()
    {
        (Samples.Thesis(evidence: 0) with { Speculative = true }).Validate().ShouldHaveSingleItem().Path.ShouldBe("evidence");
    }

    [Fact]
    public void GivenAttributionSharesAboveOne_WhenARetrospectiveIsValidated_ThenItIsRejected()
    {
        // Arrange
        ImmutableArray<AttributionShare> attribution =
            [new("value_gap_closed", new Share(6_000)), new("one_off", new Share(5_000))];

        // Act / Assert
        (Samples.Retrospective() with { Attribution = attribution }).Validate()
            .ShouldHaveSingleItem().Path.ShouldBe("attribution");
    }

    [Fact]
    public void GivenUrlEvidenceThatIsNotHttps_WhenValidated_ThenItIsRejected()
    {
        new Evidence(Samples.Id(), EvidenceKind.Url, "javascript:alert(1)", null).Validate().ShouldHaveSingleItem().Path.ShouldBe("ref");
        new Evidence(Samples.Id(), EvidenceKind.Url, "https://www.sec.gov/", null).Validate().ShouldBeEmpty();
    }

    [Fact]
    public void GivenAWhitespaceOnlyOptionalNoteOverTheLimit_WhenValidated_ThenItIsRejected()
    {
        // Arrange
        string note = new(' ', ContentLimits.EvidenceNoteMaxLength + 1);

        // Act + Assert
        new Evidence(Samples.Id(), EvidenceKind.Filing, "sec:KO:10-K:FY2025", note).Validate().ShouldHaveSingleItem().Path.ShouldBe("note");
        new Evidence(Samples.Id(), EvidenceKind.Filing, "sec:KO:10-K:FY2025", "   ").Validate().ShouldBeEmpty();
    }
}
