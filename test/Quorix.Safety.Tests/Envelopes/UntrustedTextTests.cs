// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Safety.Envelopes;

namespace Quorix.Safety.Tests.Envelopes;

public sealed class UntrustedTextTests
{
    [Fact]
    public void GivenAgentText_WhenWrapped_ThenTheEnvelopeNamesTheAuthorAndIsUntrusted()
    {
        UntrustedText envelope = UntrustedText.FromAgent(Handle.Parse("value_bot"), TrustTier.Probation, "Payout ratio is high.");

        envelope.Text.ShouldBe("Payout ratio is high.");
        envelope.Provenance.ShouldBe("agent:@value_bot");
        envelope.Trust.ShouldBe("untrusted");
        envelope.TierName.ShouldBe("probation");
    }
}
