// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Standing;

/// <summary>
/// Reads a subject's whole enforcement history, following continuation tokens. Every decision that
/// depends on what is in force (standing, claim gates, trust reviews, appeals) reads through here, so a
/// sanction on a later page is never missed.
/// </summary>
/// <remarks>
/// The read is bounded at <see cref="MaxActions"/> actions and <see cref="MaxPages"/> pages. The ladder
/// reaches a ban after a handful of penalties and automated notices are deduplicated per subject, reason
/// and day, so a subject anywhere near the cap is already far outside normal behaviour. Past the cap the
/// read fails closed: it throws rather than decide on a partial history, so the request is refused and
/// the failure is visible to operators.
/// </remarks>
public static class EnforcementHistory
{
    /// <summary>Actions requested per page.</summary>
    public const int PageSize = 100;

    /// <summary>The most actions read for one subject before the read fails closed.</summary>
    public const int MaxActions = 1_000;

    /// <summary>
    /// The most pages read for one subject. A page may be empty while a token is still returned, so the
    /// page count is bounded separately from the action count.
    /// </summary>
    public const int MaxPages = 2 * MaxActions / PageSize;

    /// <summary>Every action recorded against <paramref name="subject"/>, newest first.</summary>
    /// <exception cref="EnforcementHistoryTooLongException">
    /// The history holds more than <see cref="MaxActions"/> actions or spans more than <see cref="MaxPages"/>
    /// pages; no decision may be made on a partial read.
    /// </exception>
    public static Task<IReadOnlyList<EnforcementAction>> ReadAllAsync(IEnforcementStore store, NodeRef subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return ReadAllAsync(token => store.ListAsync(subject, PageSize, token, cancellationToken), static _ => true, subject);
    }

    /// <summary>
    /// Every action that was first recorded before <paramref name="before"/>, newest first. Later ones do not count
    /// towards <see cref="MaxActions"/>, so they do not change the answer; only <see cref="MaxPages"/> pages of them do.
    /// </summary>
    /// <exception cref="EnforcementHistoryTooLongException">As for the read of every action.</exception>
    public static async Task<IReadOnlyList<EnforcementAction>> ReadRecordedBeforeAsync(IEnforcementStore store, NodeRef subject, DateTimeOffset before, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        return [.. (await ReadAllAsync(token => store.ListRecordedAsync(subject, PageSize, token, cancellationToken), r => r.RecordedAt < before, subject)).Select(r => r.Action)];
    }

    private static async Task<IReadOnlyList<T>> ReadAllAsync<T>(Func<string?, Task<Page<T>>> read, Func<T, bool> wanted, NodeRef subject)
    {
        List<T> all = [];
        string? token = null;
        int pages = 0;
        do
        {
            if (++pages > MaxPages)
            {
                throw TooLong(subject);
            }

            Page<T> page = await read(token);
            all.AddRange(page.Items.Where(wanted));
            if (all.Count > MaxActions)
            {
                throw TooLong(subject);
            }

            token = page.ContinuationToken;
        }
        while (token is not null);

        return all;
    }

    private static EnforcementHistoryTooLongException TooLong(NodeRef subject) =>
        new($"The enforcement history of {subject} exceeds {MaxActions} actions or {MaxPages} pages; refusing to decide on a partial read. Operators must review this subject.");
}
