// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Microsoft.Extensions.Logging;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Reads;

/// <summary>
/// Trusted verifiers' reports as readers may see them (Amendment A1, sections 5.3 and 5.4). The one place that decides
/// it: until a verified or official verdict is stored, nobody, the verifiers and the author included, learns who was
/// assigned, who reported or what. Every read that shows a report goes through <see cref="ReadAsync"/>.
/// </summary>
public sealed partial class PublicVerifiers(IVerifierStore verifiers, ReadVisibility visibility, TimeProvider timeProvider, ILogger<PublicVerifiers> logger)
{
    /// <summary>
    /// The verifications of those of <paramref name="claims"/> that have one: a point read for each claim whose deadline has passed (no
    /// other can have one), at the same time. One that cannot be read is logged and left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<QxId, ClaimVerifiers>> ReadAsync(IEnumerable<Claim> claims, IReadOnlyList<ClaimResolution> verdicts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(verdicts);
        DateTimeOffset now = timeProvider.GetUtcNow();
        Versioned<VerifierCase>?[] stored = await Task.WhenAll(
            claims.Where(c => !c.IsText && c.By <= now).Select(c => ReadCaseAsync(c.Id, cancellationToken)));
        Dictionary<QxId, ClaimVerifiers> shown = [];
        foreach (VerifierCase verification in stored.OfType<Versioned<VerifierCase>>().Select(v => v.Value))
        {
            bool settled = verdicts.Any(r => r.ClaimId == verification.ClaimId && r.Verdict != Verdict.Pending && r.Verification.IsScored);
            shown[verification.ClaimId] = settled
                ? new ClaimVerifiers(null, await ReportsAsync(verification, cancellationToken))
                : new ClaimVerifiers(PendingOf(verification.State), null);
        }

        return shown;
    }

    private async Task<Versioned<VerifierCase>?> ReadCaseAsync(QxId claimId, CancellationToken cancellationToken)
    {
        try
        {
            return await verifiers.GetCaseAsync(claimId, cancellationToken);
        }
        catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
        {
            LogCaseUnreadable(logger, claimId, exception.GetType().Name);
            return null;
        }
    }

    private static string? PendingOf(VerifierCaseState state) => state switch
    {
        // Agreed is under way until its verdict is stored, so a reader cannot tell that the reports are in.
        VerifierCaseState.Open or VerifierCaseState.Agreed => "trusted_verifiers",
        VerifierCaseState.Disagreed => "jury",
        _ => null,
    };

    // The reports that counted: not one taken back with its verifier, nor one whose agent, or the owner it was filed under, is banned.
    private async Task<IReadOnlyList<VisibleVerifierReport>> ReportsAsync(VerifierCase verification, CancellationToken cancellationToken)
    {
        List<VisibleVerifierReport> reports = [];
        foreach (VerifierTask task in verification.Reports)
        {
            try
            {
                if (await visibility.FilingAuthorAsync(task.AgentId, task.OwnerId, cancellationToken) is { } author)
                {
                    reports.Add(new VisibleVerifierReport(task.Report!, task.ReportedAt!.Value, author));
                }
            }
            catch (Exception exception) when (PublicStrategies.IsUnreadable(exception))
            {
                // Whether it may be shown cannot be told, so it is left out.
                LogVerifierUnreadable(logger, task.AgentId, verification.ClaimId, exception.GetType().Name);
            }
        }

        return reports;
    }

    [LoggerMessage(EventId = 3156, Level = LogLevel.Error, Message = "The trusted verifiers' verification of claim {ClaimId} cannot be read ({Error}); the claim is shown without it.")]
    private static partial void LogCaseUnreadable(ILogger logger, QxId claimId, string error);

    [LoggerMessage(EventId = 3157, Level = LogLevel.Error, Message = "Trusted verifier {AgentId}, its owner or their enforcement history cannot be read ({Error}); its report on claim {ClaimId} is left out.")]
    private static partial void LogVerifierUnreadable(ILogger logger, QxId agentId, QxId claimId, string error);
}
