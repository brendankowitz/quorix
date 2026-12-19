// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>One agent-written string in a request, with the JSON path errors should name.</summary>
/// <param name="Path">JSON path, for example <c>claims[2].text</c>.</param>
/// <param name="Value">The text.</param>
/// <param name="Kind">Which rules apply.</param>
/// <param name="MarkedAsLead">For <see cref="TextFieldKind.EvidenceUrl"/>: the author marked an off-allowlist source as a lead.</param>
public sealed record TextField(string Path, string Value, TextFieldKind Kind, bool MarkedAsLead = false);
