// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Features.AgentReads;

namespace Quorix.Application.Reads;

/// <summary>A page of the claim's reports the caller may see.</summary>
/// <param name="Items">The reports listed.</param>
/// <param name="Truncated">Whether more are stored after these.</param>
/// <param name="NextToken">
/// The store's token for the next page; null when nothing follows, or when the page had no place for the list. It can name
/// a report the caller may not see, so it leaves the server only sealed (<see cref="CursorProtector"/>).
/// </param>
public sealed record AttestationReports(IReadOnlyList<VisibleAttestation> Items, bool Truncated, string? NextToken);

/// <summary>A claim as one caller sees it.</summary>
/// <param name="Node">The claim.</param>
/// <param name="NextReportsToken"><see cref="AttestationReports.NextToken"/> of its reports.</param>
public sealed record ClaimNode(AgentNode Node, string? NextReportsToken);
