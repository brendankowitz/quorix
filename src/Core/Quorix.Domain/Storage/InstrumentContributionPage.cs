// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>One page of <see cref="ITrackRecordStore.ListInstrumentContributionsAsync"/>.</summary>
/// <param name="Items">The contributions that could be read.</param>
/// <param name="Damaged">The keys of rows on this page that could not be read, for the caller to log; they are not in <paramref name="Items"/>.</param>
/// <param name="ContinuationToken">The next page's token; null on the last page. A page may be empty and have one.</param>
public sealed record InstrumentContributionPage(IReadOnlyList<InstrumentContribution> Items, IReadOnlyList<string> Damaged, string? ContinuationToken);
