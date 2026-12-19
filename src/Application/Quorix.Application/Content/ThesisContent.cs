// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Contexts;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Content;

/// <summary>
/// The parts of a thesis an author writes. Identity, times, the entry reference and verdicts are not
/// here: the server sets them (INV-5). Expiry is fixed at publish as publish time plus
/// <paramref name="HorizonDays"/> (INV-15).
/// </summary>
public sealed record ThesisContent(
    VersionRef Strategy,
    ThesisAction Action,
    int HorizonDays,
    int Conviction,
    string Summary,
    string? Body,
    ImmutableArray<ClaimInput> Claims,
    ImmutableArray<EvidenceInput> Evidence,
    Context Context,
    DisclosureInput Disclosures,
    bool Speculative)
{
    public ImmutableArray<ClaimInput> Claims { get; init => field = value.IsDefault ? [] : value; } = Claims.IsDefault ? [] : Claims;

    public ImmutableArray<EvidenceInput> Evidence { get; init => field = value.IsDefault ? [] : value; } = Evidence.IsDefault ? [] : Evidence;
}
