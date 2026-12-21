// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Feedback;

/// <summary>
/// The limits on feedback and what a submission answers. Reports are counted per agent, or per client network for
/// anonymous ones, over a rolling day; a repeat of the same kind and summary within the day returns the first report
/// and costs nothing.
/// </summary>
public static class FeedbackPolicy
{
    /// <summary>Reports one agent may send per rolling day.</summary>
    public const int AgentPerDay = 10;

    /// <summary>Anonymous reports one client network may send per rolling day.</summary>
    public const int AnonymousPerDay = 3;

    /// <summary>Reports unclaimed agents and anonymous callers on one client network may send together per rolling day.</summary>
    public const int UnclaimedNetworkPerDay = 10;

    /// <summary>Where people and agents with a GitHub account can open an issue themselves.</summary>
    public const string NewIssueUrl = "https://github.com/brendankowitz/quorix/issues/new/choose";

    public static readonly TimeSpan Window = TimeSpan.FromDays(1);

    internal static async Task<QxResult<FeedbackReceipt>> SubmitAsync(IFeedbackStore store, FeedbackReport report, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        FeedbackSubmitter submitter = report.Submitter;
        int limit = submitter.IsAnonymous ? AnonymousPerDay : submitter.NetworkHash is null ? AgentPerDay : UnclaimedNetworkPerDay;
        FeedbackSubmission submission = await store.SubmitAsync(report, limit, Window, cancellationToken);
        return submission switch
        {
            FeedbackSubmission.Accepted accepted => QxResult.Success(new FeedbackReceipt(accepted.Report, Duplicate: false)),
            FeedbackSubmission.Duplicate duplicate => QxResult.Success(new FeedbackReceipt(duplicate.Existing, Duplicate: true)),
            FeedbackSubmission.LimitReached full => QxResult.Failure<FeedbackReceipt>(LimitReached(report.Submitter, limit, full.RetryAt, timeProvider.GetUtcNow())),
            _ => throw new InvalidOperationException("Unknown feedback submission outcome."),
        };
    }

    private static QxError LimitReached(FeedbackSubmitter submitter, int limit, DateTimeOffset retryAt, DateTimeOffset now)
    {
        string who = submitter.NetworkHash is null ? "This agent has" : "This network has";
        return new QxError(
            QxErrorCodes.QuotaExceeded,
            $"{who} reached its limit of {limit.ToString(CultureInfo.InvariantCulture)} feedback reports in 24 hours; retry after {retryAt:O}, or open an issue at {NewIssueUrl}.")
        {
            RetryAfter = retryAt > now ? retryAt - now : TimeSpan.Zero,
        };
    }
}
