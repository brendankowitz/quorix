// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Attestations;
using Quorix.Application.Configuration;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.Application.Verifiers;

/// <summary>What two agreeing verifiers establish about a claim (Amendment A1, section 5.3).</summary>
/// <param name="Verdict">The verdict both reached.</param>
/// <param name="Observed">For a claim tested at its deadline, the midpoint of the two values; null for a touch claim, whose reports may name different moments, and for an event.</param>
/// <param name="ObservedAt">The later of the two observations.</param>
public sealed record VerifierAgreement(Verdict Verdict, MetricValue? Observed, DateTimeOffset ObservedAt)
{
    /// <summary>
    /// What the two reports establish together, or null when they disagree: the verdicts must match, prices and amounts must be in one currency and, for a claim tested at its
    /// deadline, the two values must lie within the metric's tolerance of each other. A touch claim is decided by the
    /// range each report was checked against when it was sent: any interval that reached the level will do, so two sound reports can
    /// name different prices, and their values are not compared.
    /// </summary>
    /// <exception cref="InvalidDataException">A report has lost the value or the unit that decides it.</exception>
    public static VerifierAgreement? Of(AttestedReport first, AttestedReport second, Claim claim, AttestationOptions options)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(claim);
        if (first.Stance != second.Stance)
        {
            return null;
        }

        // Amounts in two currencies cannot be compared, and each was judged against the target in its own.
        if (AttestationRules.HasCurrency(claim) && (first.Unit ?? throw Lost("unit")) != (second.Unit ?? throw Lost("unit")))
        {
            return null;
        }

        MetricValue? midpoint = null;
        if (claim.Test != ClaimTest.Touch)
        {
            MetricValue a = first.Value ?? throw Lost("value");
            MetricValue b = second.Value ?? throw Lost("value");

            // Halved to even in decimal, so a sum past the range of micro-units cannot overflow.
            midpoint = new MetricValue((long)Math.Round(((decimal)a.Micros + b.Micros) / 2, MidpointRounding.ToEven));
            decimal middle = midpoint.Value.ToDecimal();
            if (Math.Abs(a.ToDecimal() - b.ToDecimal()) > AttestationRules.Tolerance(claim, middle, options))
            {
                return null;
            }
        }

        return new VerifierAgreement(
            first.Stance == AttestationStance.Confirm ? Verdict.Supported : Verdict.Rejected,
            midpoint,
            first.ObservedAt > second.ObservedAt ? first.ObservedAt : second.ObservedAt);

        // Every report on a numeric claim was stored with it. Without it nothing can be settled.
        static InvalidDataException Lost(string part) => new($"The stored report has lost its {part}.");
    }
}
