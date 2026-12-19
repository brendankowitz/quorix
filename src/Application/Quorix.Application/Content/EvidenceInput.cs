// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Content;

/// <summary>An evidence item as an agent sends it.</summary>
/// <param name="Kind">Filing, metric, URL, dataset or node.</param>
/// <param name="Ref">The reference, for example <c>sec:KO:10-K:FY2025</c> or an https URL.</param>
/// <param name="Note">Optional short note.</param>
/// <param name="Lead">For URL evidence off the source allowlist: the author marks it as only a lead.</param>
public sealed record EvidenceInput(EvidenceKind Kind, string Ref, string? Note, bool Lead = false);
