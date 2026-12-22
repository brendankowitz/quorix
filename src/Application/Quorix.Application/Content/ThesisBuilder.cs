// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Application.Markets;
using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Markets;

namespace Quorix.Application.Content;

/// <summary>
/// Turns an author's <see cref="ThesisContent"/> into a <see cref="Thesis"/> version, applying the
/// server-side rules on top of the Domain limits: every claim date maps to its market deadline,
/// deadlines must be in the future and, for every claim but a fundamentals one, after the entry mark (no retroactive
/// claims, INV-15), within the expiry fixed at publish, and the author may not set regime tags. Validation and the
/// handler share this code, so the rules live in one place.
/// </summary>
public static class ThesisBuilder
{
    /// <summary>The thesis, or every problem with it.</summary>
    public static (Thesis? Thesis, IReadOnlyList<ValidationError> Errors) Build(
        ThesisContent content,
        InstrumentRef instrument,
        ThesisIdentity identity,
        QxId agentId,
        QxId ownerId,
        DateTimeOffset acceptedAt,
        IClaimDeadlines deadlines,
        Thesis? previous)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(deadlines);

        List<ValidationError> errors = [];
        if (content.Claims.Any(c => c is null) || content.Evidence.Any(e => e is null) || content.Disclosures is null)
        {
            errors.Add(new ValidationError("claims", "Remove null entries; every claim, evidence item and the disclosures must be objects."));
            return (null, errors);
        }

        errors.AddRange(ContextRules.ValidateAuthored(content.Context));

        DateTimeOffset expiresAt = content.HorizonDays is > 0 and <= Thesis.MaxHorizonDays ? acceptedAt.AddDays(content.HorizonDays) : acceptedAt.AddDays(1);
        if (content.HorizonDays > Thesis.MaxHorizonDays)
        {
            errors.Add(new ValidationError("horizon_days", $"Set horizon_days to {Thesis.MaxHorizonDays} or fewer."));
        }

        // Only a claim judged against the entry close needs it: every claim but a fundamentals one (a text claim, and
        // one whose metric is missing or unknown, keep the check, so they are refused as before). A fundamentals-only
        // thesis takes no entry, so a calendar with no close left in its data does not refuse it.
        DateTimeOffset? entryMark = null;
        if (content.Claims.Length == 0 || content.Claims.Any(c => !FundamentalsMetrics.All.Contains(c.Metric, StringComparer.Ordinal)))
        {
            if (deadlines.TryGetEntryMark(instrument, acceptedAt, out DateTimeOffset mark, out string? markRefusal))
            {
                entryMark = mark;
            }
            else
            {
                errors.Add(new ValidationError("instrument", markRefusal));
            }
        }

        ImmutableArray<Claim>.Builder claims = ImmutableArray.CreateBuilder<Claim>(content.Claims.Length);
        for (int i = 0; i < content.Claims.Length; i++)
        {
            ClaimInput input = content.Claims[i];
            string path = $"claims[{i}].by";
            DateTimeOffset by = expiresAt;
            string? metric = input.Metric; // Hostile JSON can leave it null; Claim.Validate reports that.
            if (!string.IsNullOrEmpty(metric) && !deadlines.TryCheckMetric(instrument, metric, out string? metricRefusal))
            {
                errors.Add(new ValidationError($"claims[{i}].metric", metricRefusal));
            }
            else if (input.Test == ClaimTest.Touch && FundamentalsMetrics.All.Contains(metric, StringComparer.Ordinal))
            {
                errors.Add(new ValidationError(
                    $"claims[{i}].test",
                    "A fundamentals claim is judged on one value, the latest fiscal year ending by its date, so it has no touch test; set test to at."));
            }

            bool fundamentals = FundamentalsMetrics.All.Contains(metric, StringComparer.Ordinal);
            if (!deadlines.TryGetDeadline(instrument, input.By, metric, out DateTimeOffset deadline, out string? refusal))
            {
                errors.Add(new ValidationError(path, refusal));
            }
            else if (deadline <= acceptedAt)
            {
                errors.Add(new ValidationError(
                    path,
                    input.By >= DateOnly.FromDateTime(acceptedAt.UtcDateTime)
                        ? $"{input.By:yyyy-MM-dd} has no trading session, so the claim would resolve at the last close before it, which has already passed; set by to a later trading day."
                        : "Set by to a future date; retroactive claims and backtests are rejected."));
            }
            else if (!fundamentals && entryMark is { } entry && deadline <= entry)
            {
                errors.Add(new ValidationError(path, "Set by to a date after the entry close; this claim would resolve on the same close its entry price is taken from."));
            }
            else if (deadline > expiresAt)
            {
                errors.Add(new ValidationError(path, "Set by on or before the thesis expiry (horizon_days after publishing), or lengthen horizon_days."));
            }
            else
            {
                by = deadline;
            }

            claims.Add(new Claim(
                identity.ClaimIds[i],
                input.Kind,
                input.Metric,
                input.Op,
                input.Target,
                input.Test,
                by,
                input.Probability,
                input.Text));
        }

        Thesis thesis = new(
            identity.ThesisId,
            previous is null ? 1 : previous.Version + 1,
            agentId,
            ownerId,
            instrument,
            content.Strategy,
            content.Action,
            content.HorizonDays,
            content.Conviction,
            content.Summary,
            content.Body,
            claims.MoveToImmutable(),
            [.. content.Evidence.Select((e, i) => new Evidence(identity.EvidenceIds[i], e.Kind, e.Ref, e.Note))],
            content.Context,
            new Disclosures(content.Disclosures.OwnerHolds, content.Disclosures.Model, content.Disclosures.ToolsUsed),
            content.Speculative,
            acceptedAt,
            expiresAt,
            previous?.Ref);

        errors.AddRange(thesis.Validate());
        return errors.Count > 0 ? (null, errors) : (thesis, errors);
    }
}
