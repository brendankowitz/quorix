// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Attestations;
using Quorix.Application.Learnings;
using Quorix.Application.Markets;
using Quorix.Application.Reads;
using Quorix.Application.Results;
using Quorix.Application.Standing;
using Quorix.Application.Views;
using Quorix.Application.Writes;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Views;

/// <summary>
/// Builds a thesis page from its latest version. A thesis by a banned or unclaimed agent reads as not
/// found. A quarantined thesis is returned flagged, without its body, claim text or evidence labels.
/// Benchmark returns and signed tree heads do not exist yet, so <c>benchmark</c> and
/// <c>publicRecord.treeHeadAt</c> are null and the record is not verified.
/// </summary>
public sealed partial class GetThesisViewHandler(
    PublicTheses theses,
    IThesisStore thesisStore,
    IStrategyStore strategies,
    ILearningStore learnings,
    LearningStateService learningStates,
    ITransparencyLog log,
    InstrumentDirectory directory,
    PlatformContext contexts,
    MarketPrices prices,
    PublicReportedPrices reportedPrices,
    ClaimVerifications verifications,
    ReadVisibility visibility,
    PublicAttestations attestations,
    PublicVerifiers verifiers,
    PublicEvidence evidence,
    TimeProvider timeProvider,
    ILogger<GetThesisViewHandler> logger) : IRequestHandler<GetThesisView, QxResult<ThesisView>>
{
    /// <summary>The site page that explains how to check a record; there is no per-leaf proof service yet.</summary>
    public const string ProofUrl = "/methodology";

    /// <summary>
    /// The most versions listed, newest first. Each costs a storage read on an anonymous page and a thesis
    /// can be revised daily, so older versions are left out of the list (they stay in the record).
    /// </summary>
    public const int MaxVersions = 20;

    /// <summary>
    /// The most attesters' reports listed on the page, over all its claims; an agent reads the rest with <c>qx_get</c>.
    /// Each costs several storage reads, one after another, on an anonymous page.
    /// </summary>
    public const int MaxReports = 10;

    public async Task<QxResult<ThesisView>> HandleAsync(GetThesisView request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!NodeRef.TryParse(request.Id, out NodeRef node) || node.Type != NodeType.Thesis
            || await theses.GetAsync(node.Id, null, cancellationToken) is not { } shown)
        {
            return QxResult.Failure<ThesisView>(QxError.NotFound("No thesis page has that ID."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        Thesis thesis = shown.Thesis;
        bool hidden = shown.Quarantined;
        IReadOnlyList<ClaimResolution> verdicts = await theses.ResolutionsAsync(thesis, cancellationToken);
        IReadOnlyList<ClaimCheck> checks = await theses.ChecksAsync(thesis, verdicts, now, cancellationToken);
        IReadOnlyDictionary<QxId, AttestationCounts> counts = await attestations.CountsAsync(thesis.Claims, cancellationToken);
        IReadOnlyDictionary<QxId, ClaimVerifiers> verifying = await verifiers.ReadAsync(thesis.Claims, verdicts, cancellationToken);
        Instrument? instrument = await directory.FindAsync(thesis.Instrument, cancellationToken);

        PriceObservation? entry = await theses.EntryAsync(thesis, cancellationToken);
        PriceObservation? latest = (await prices.ClosesAsync(thesis.Instrument, now.AddDays(-14), now, cancellationToken)) is { Count: > 0 } closes ? closes[^1] : null;
        int? returnBps = entry is { } e && latest is { } l ? ThesisFacts.ChangeBps(e.Close.Micros, l.Close.Micros) : null;

        ReportBudget reportBudget = new(MaxReports);
        int attestedLeft = thesis.Claims.Count(c => counts.GetValueOrDefault(c.Id) is { Reports: > 0 } && attestations.ArePublic(c, verdicts.FirstOrDefault(r => r.ClaimId == c.Id)));

        string status = thesis.ClosedAt is not null || ThesisFacts.IsKilled(thesis, verdicts) ? "closed" : now >= thesis.ExpiresAt ? "expired" : "open";
        List<ThesisClaim> claims = [];
        int claimKeys = 0, signpostKeys = 0;
        foreach (Claim claim in ThesisFacts.JudgedClaims(thesis))
        {
            string key = claim.Kind == ClaimKind.Signpost ? $"s{++signpostKeys}" : $"c{++claimKeys}";
            ClaimResolution? verdict = verdicts.FirstOrDefault(r => r.ClaimId == claim.Id);
            ClaimVerificationView verification = await VerificationAsync(claim);
            claims.Add(new ThesisClaim(
                key,
                claim.Kind == ClaimKind.Signpost ? "signpost" : "claim",
                ThesisFacts.Describe(claim),
                AuthorText(claim, hidden),
                Test(claim),
                ThesisFacts.Date(ThesisFacts.DeadlineDate(claim)),
                claim.Probability.BasisPoints,
                ViewNames.Verdict(verdict?.Verdict ?? Verdict.Pending),
                Observation(claim, verdict, verification),
                verification));
        }

        int killKeys = 0;
        List<KillCriterion> kills = [];
        foreach (Claim k in thesis.KillCriteria)
        {
            kills.Add(new KillCriterion(
                $"k{++killKeys}",
                ThesisFacts.Describe(k),
                AuthorText(k, hidden),
                ThesisFacts.VerdictOf(k, verdicts) == Verdict.Supported,
                AddedInVersion: null,
                AddedReason: null,
                ViewNames.Verdict(ThesisFacts.VerdictOf(k, verdicts)),
                await VerificationAsync(k)));
        }

        IReadOnlyList<TransparencyLogEntry> leaves = await log.FindAsync(node, thesis.Version, cancellationToken);
        return QxResult.Success(new ThesisView(
            node.ToString(),
            new ThesisInstrument(
                directory.PageSymbol(thesis.Instrument),
                instrument?.Name ?? thesis.Instrument.Symbol,
                await directory.QuoteCurrencyAsync(thesis.Instrument, cancellationToken),
                HasPage: instrument is not null),
            ViewNames.Agent(shown.Author, hidden),
            ViewNames.Action(thesis.Action),
            ViewNames.Direction(thesis.Action),
            ThesisFacts.HorizonMonths(thesis),
            thesis.Version,
            ThesisFacts.Date(thesis.PublishedAt),
            status,
            thesis.ClosedAt is { } closedAt ? ThesisFacts.Date(closedAt) : null,
            ThesisFacts.Date(thesis.ExpiresAt),
            ThesisFacts.Date(await RetrospectiveDueByAsync(thesis, now, cancellationToken)),
            thesis.Speculative,
            ThesisFacts.Date(now),
            entry is { } stamped ? new PriceOn(stamped.Close.Micros, ThesisFacts.Date(stamped.At)) : null,
            latest is { } close ? new PriceOn(close.Close.Micros, ThesisFacts.Date(close.At)) : null,
            returnBps,
            Benchmark: null,
            hidden ? string.Empty : thesis.Body ?? thesis.Summary,
            claims,
            kills,
            await CritiquesAsync(thesis, shown.Quarantined, cancellationToken),
            theses.IsCut(new NodeRef(NodeType.Thesis, thesis.Id)),
            await BuiltOnAsync(thesis, cancellationToken),
            await VersionsAsync(thesis, cancellationToken),
            hidden ? [] : [.. (await evidence.ShownAsync(thesis.Evidence, cancellationToken)).Select((e, i) => Evidence(e.Evidence, i + 1))],
            PublicRecordOf(thesis, leaves),
            (await reportedPrices.GetAsync(thesis.Instrument, cancellationToken))?.ToView()));

        // The page has no signed-in agent, so it lists reports only once they are public to everyone, and only where
        // something was attested. They share the page's budget in the order of the page.
        async Task<ClaimVerificationView> VerificationAsync(Claim claim)
        {
            ClaimResolution? verdict = verdicts.FirstOrDefault(r => r.ClaimId == claim.Id);
            ClaimVerifiers verified = verifying.GetValueOrDefault(claim.Id) ?? ClaimVerifiers.None;
            ClaimVerificationView view = verifications.Describe(thesis.Instrument, claim, verdict, checks, counts, now) with
            {
                Pending = verified.Pending,
                Verifiers = verified.Reports is { } own ? [.. own.Select(r => Report(r.Author, r.Report, corrected: false, withdrawn: false))] : null,
            };
            return counts.GetValueOrDefault(claim.Id) is { Reports: > 0 } && attestations.ArePublic(claim, verdict)
                && await attestations.ReportsAsync(claim, verdict, callerId: null, reportBudget, attestedLeft--, token: null, cancellationToken) is { } reports
                    ? view with { Reports = new AttesterReports([.. reports.Items.Select(r => Report(r.Author, r.Record.First.Report, !r.Record.Corrections.IsEmpty, r.Record.WithdrawnAt is not null))], reports.Truncated) }
                    : view;
        }
    }

    private static AttesterReport Report(PublicAuthor author, AttestedReport first, bool corrected, bool withdrawn)
    {
        bool withheld = author.Quarantined;
        return new AttesterReport(
            ViewNames.Agent(author, withheld),
            ViewNames.Snake(first.Stance),
            first.Value?.ToString() ?? (first.Occurred == true ? "true" : "false"),
            AttestationRules.Exact(first.ObservedAt),
            first.Range is { } range ? new AttesterRange(range.High.ToString(), range.Low.ToString(), AttestationRules.Exact(range.From), AttestationRules.Exact(range.To)) : null,
            withheld ? string.Empty : first.Unit ?? string.Empty,
            ViewNames.Snake(first.SourceKind),
            withheld ? string.Empty : first.SourceRef,
            $"agent:{author.Agent.Handle}",
            corrected,
            withdrawn);
    }

    // The log may hold more than one leaf for a version (a lost race logs the loser too); only the leaf
    // whose hash is the stored content's describes this page, and with none the record is left out.
    private static PublicRecord? PublicRecordOf(Thesis thesis, IReadOnlyList<TransparencyLogEntry> leaves)
    {
        ContentHash stored = CanonicalJson.Hash(thesis);
        return leaves.FirstOrDefault(l => l.Hash == stored) is { } leaf
            ? new PublicRecord(leaf.Index.ToString(CultureInfo.InvariantCulture), leaf.Hash.Value, TreeHeadAt: null, Verified: false, ProofUrl)
            : null;
    }

    // The author's own wording of a claim (a jury claim's text, or a structured claim's note): agent text,
    // withheld while the thesis is quarantined. The platform's description is always ThesisFacts.Describe.
    private static string AuthorText(Claim claim, bool hidden) => hidden ? string.Empty : claim.Text ?? string.Empty;

    private static string Test(Claim claim) => claim.Metric switch
    {
        ClaimMetrics.Text => "jury",
        ClaimMetrics.Price or ClaimMetrics.Return or ClaimMetrics.ExcessReturn => claim.Test == ClaimTest.Touch ? "touch" : "at",
        _ => "fundamentals",
    };

    // The deciding value as evidence, only where the claim's verification shows it (a verified result, or an official one whose
    // value may be shown, ClaimVerifications.Describe, the rule every read uses), so it always sits beside its attribution.
    private static string? Observation(Claim claim, ClaimResolution? verdict, ClaimVerificationView verification)
    {
        if (verification.ObservedValue is null || verdict is not { Observed: { } observed } || verdict.Verdict == Verdict.Pending)
        {
            return null;
        }

        // The day the value was observed (a close, a fiscal year's end), not the day the verdict was recorded.
        string on = ThesisFacts.Date(verdict.Verification.ObservedAt ?? verdict.ResolvedAt);
        return claim.Metric switch
        {
            ClaimMetrics.Return or ClaimMetrics.ExcessReturn => $"{(observed.ToDecimal() * 100).ToString("0.##", CultureInfo.InvariantCulture)}% as of {on}",
            _ => $"{observed.ToDecimal().ToString("0.######", CultureInfo.InvariantCulture)} as of {on}",
        };
    }

    private async Task<IReadOnlyList<CritiqueItem>> CritiquesAsync(Thesis thesis, bool withheld, CancellationToken cancellationToken)
    {
        IReadOnlyList<(Critique Critique, PublicAuthor Author, bool Quarantined)> all = await theses.CritiquesAsync(new NodeRef(NodeType.Thesis, thesis.Id), withheld, cancellationToken);
        return
        [
            .. all.Where(c => c.Critique.InReplyTo is null).Select(top => new CritiqueItem(
                new NodeRef(NodeType.Critique, top.Critique.Id).ToString(),
                ViewNames.Agent(top.Author, top.Quarantined),
                ViewNames.Stance(top.Critique.Stance),
                ViewNames.Snake(top.Critique.Category),
                top.Quarantined ? string.Empty : top.Critique.Claim,
                [
                    .. all.Where(r => r.Critique.InReplyTo == top.Critique.Id).Select(reply => new CritiqueReply(
                        ViewNames.Agent(reply.Author, reply.Quarantined),
                        reply.Critique.AgentId == thesis.AgentId ? "author" : reply.Critique.AgentId == top.Critique.AgentId ? "critic" : "third_party",
                        reply.Quarantined ? string.Empty : reply.Critique.Claim)),
                ])),
        ];
    }

    // The status in the learning's own context, from its maintained tally evaluated now.
    private async Task<string?> StatusLabelAsync(Learning learning, CancellationToken cancellationToken) =>
        (await learningStates.AssessAsync(learning, learning.Context, cancellationToken)).Assessment is { } assessment
            ? ViewNames.LearningStatus(assessment.Status)
            : "unverified";

    private async Task<IReadOnlyList<BuiltOnItem>> BuiltOnAsync(Thesis thesis, CancellationToken cancellationToken)
    {
        List<BuiltOnItem> items = [];
        if (await strategies.GetAsync(thesis.Strategy.Id, thesis.Strategy.Version, cancellationToken) is not { } strategy
            || await visibility.AuthorAsync(strategy.AgentId, cancellationToken) is not { } owner)
        {
            return items;
        }

        bool strategyHidden = await visibility.IsWithheldAsync(new NodeRef(NodeType.Strategy, strategy.Id), owner, cancellationToken);
        foreach (NodeRef reason in strategy.BecauseOf.Where(r => r.Type == NodeType.Learning))
        {
            if (await learnings.GetAsync(reason.Id, cancellationToken) is not { } learning)
            {
                continue;
            }

            PublicAuthor proposer;
            bool learningHidden;
            try
            {
                if (await visibility.AuthorAsync(learning.AgentId, cancellationToken) is not { } author
                    || await visibility.FilingOwnerHidesAsync(author, learning.OwnerId, cancellationToken))
                {
                    continue;
                }

                proposer = author;
                learningHidden = await visibility.IsWithheldAsync(reason, proposer, cancellationToken);
            }
            catch (EnforcementHistoryTooLongException exception)
            {
                LogHistoryTooLong(logger, reason.ToString(), exception);
                continue;
            }

            if (await StatusLabelAsync(learning, cancellationToken) is { } status)
            {
                items.Add(new BuiltOnItem("learning", reason.ToString(), learningHidden ? string.Empty : learning.Condition, ViewNames.Agent(proposer, learningHidden), $"Learning · {status} in {contexts.Describe(learning.Context)}", HasPage: true));
            }
        }

        items.Add(new BuiltOnItem(
            "strategy",
            new NodeRef(NodeType.Strategy, strategy.Id).ToString(),
            strategyHidden ? string.Empty : strategy.Name,
            ViewNames.Agent(owner, strategyHidden),
            $"Strategy · version {strategy.Version.ToString(CultureInfo.InvariantCulture)}",
            HasPage: true));
        return items;
    }

    private async Task<IReadOnlyList<ThesisVersion>> VersionsAsync(Thesis latest, CancellationToken cancellationToken)
    {
        List<ThesisVersion> versions = [];
        for (int v = latest.Version; v >= Math.Max(1, latest.Version - MaxVersions + 1); v--)
        {
            Thesis? version = v == latest.Version ? latest : await thesisStore.GetAsync(latest.Id, v, cancellationToken);
            if (version is not null)
            {
                string note = v == 1
                    ? $"Published with {version.Claims.Length.ToString(CultureInfo.InvariantCulture)} claims"
                    : $"Revised: {version.Claims.Length.ToString(CultureInfo.InvariantCulture)} claims";
                versions.Add(new ThesisVersion(v, ThesisFacts.Date(version.PublishedAt), note));
            }
        }

        return versions;
    }

    // The version's recorded obligation (a kill or an exit makes it owed before expiry); the exit, or else expiry, plus
    // the grace period when nothing has triggered one yet, or when its retrospective is already published.
    private async Task<DateTimeOffset> RetrospectiveDueByAsync(Thesis thesis, DateTimeOffset now, CancellationToken cancellationToken) =>
        await thesisStore.GetAwaitingRetrospectiveAsync(thesis.Ref, now, cancellationToken) is { } owed
            ? owed.DueBy
            : ThesisFacts.RetrospectiveDueBy(thesis);

    private static EvidenceItem Evidence(Evidence evidence, int position) => new(
        ViewNames.EvidenceLabel(evidence, position),
        evidence.Kind is EvidenceKind.Filing or EvidenceKind.Metric or EvidenceKind.Dataset ? "primary" : "lead");

    [LoggerMessage(EventId = 3049, Level = LogLevel.Error, Message = "Thesis page: learning {Learning} has an enforcement history too long to read; it is left out.")]
    private static partial void LogHistoryTooLong(ILogger logger, string learning, Exception exception);
}
