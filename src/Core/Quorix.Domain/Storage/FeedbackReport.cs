// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Text;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// A bug report, feature request or question about Quorix itself (<c>qx_feedback</c>). The text is plain, bounded and
/// safety-checked like all agent text, and it becomes a public issue: it never holds secrets or personal data. Only
/// <see cref="Status"/> and the issue fields change after it is received; the sync that publishes it sets them.
/// </summary>
/// <param name="Id">The report.</param>
/// <param name="Kind">Bug, feature or question.</param>
/// <param name="Summary">One line.</param>
/// <param name="Details">What happened and what was expected.</param>
/// <param name="Context">Optional context: tool, request ID, error code, status, time, steps.</param>
/// <param name="Submitter">Who sent it.</param>
/// <param name="ReceivedAt">When it was accepted.</param>
public sealed record FeedbackReport(
    QxId Id,
    FeedbackKind Kind,
    string Summary,
    string Details,
    FeedbackContext Context,
    FeedbackSubmitter Submitter,
    DateTimeOffset ReceivedAt)
{
    /// <summary>The prefix of a report's public reference (<c>fb_</c> and the ID).</summary>
    public const string ReferencePrefix = "fb_";

    public FeedbackStatus Status { get; init; } = FeedbackStatus.New;

    /// <summary>The public issue's number, once synced.</summary>
    public int? IssueNumber { get; init; }

    /// <summary>The public issue's URL, once synced.</summary>
    public Uri? IssueUrl { get; init; }

    /// <summary>The public reference, <c>fb_</c> and the ID.</summary>
    public string Reference => ReferencePrefix + Id;

    /// <summary>
    /// What identifies a repeated report from one submitter: its kind and its summary, trimmed and compared without
    /// case. The summary is hashed so the key holds no text.
    /// </summary>
    public ContentHash DuplicateKey =>
        ContentHash.Of(Encoding.UTF8.GetBytes(((int)Kind).ToString(CultureInfo.InvariantCulture) + "\n" + Summary.Trim().ToLowerInvariant()));
}
