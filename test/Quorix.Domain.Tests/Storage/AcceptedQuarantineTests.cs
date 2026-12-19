// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Domain.Tests.Storage;

public sealed class AcceptedQuarantineTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void GivenBlankReasonCode_WhenConstructedOrCopied_ThenItIsRejected(string? reasonCode)
    {
        // Arrange
        AcceptedQuarantine valid = new(new QxId(1), "classifier_uncertain_low", "2026-06");

        // Act
        Action construct = () => _ = new AcceptedQuarantine(new QxId(1), reasonCode!, "2026-06");
        Action copy = () => _ = valid with { ReasonCode = reasonCode! };

        // Assert
        construct.ShouldThrow<ArgumentException>().ParamName.ShouldBe(nameof(AcceptedQuarantine.ReasonCode));
        copy.ShouldThrow<ArgumentException>();
        valid.ReasonCode.ShouldBe("classifier_uncertain_low");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void GivenBlankRulesVersion_WhenConstructedOrCopied_ThenItIsRejected(string? rulesVersion)
    {
        // Arrange
        AcceptedQuarantine valid = new(new QxId(1), "classifier_uncertain_low", "2026-06");

        // Act
        Action construct = () => _ = new AcceptedQuarantine(new QxId(1), "classifier_uncertain_low", rulesVersion!);
        Action copy = () => _ = valid with { RulesVersion = rulesVersion! };

        // Assert
        construct.ShouldThrow<ArgumentException>().ParamName.ShouldBe(nameof(AcceptedQuarantine.RulesVersion));
        copy.ShouldThrow<ArgumentException>();
        valid.RulesVersion.ShouldBe("2026-06");
    }
}
